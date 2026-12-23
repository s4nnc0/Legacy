using System.Buffers.Binary;
using System.Collections.Concurrent;
using Legacy.Server.Domain;
using Legacy.Server.Game;

namespace Legacy.Server.Battle;

/// <summary>What a Campaign front's battle is: decided when its room is created, shown by the room, sent at bootstrap.</summary>
public sealed record CampaignBattlePlan(uint Campaign, byte Battlefield, byte Front, int Side, byte OwnForce, byte EnemyForce,
    byte Map, byte Variant, IReadOnlyList<CampaignMeleeObject> Participants, int TimeLimitSeconds)
{
    public const int ParticipantCount = 8;

    public CampaignMeleeObject Player => Participants[0];

    /// <summary>Every NPC group the battle can materialize: field groups and garrisons (<see cref="CampaignNpcPlanner"/>).</summary>
    public IReadOnlyList<CampaignNpcSource> Sources { get; init; } = [];

    /// <summary>The bases of LoadData/4002/0200.bin for this map and variant, sent in the bootstrap world.</summary>
    public IReadOnlyList<CampaignMeleeBase> Bases { get; init; } = [];

    /// <summary>The town the War Council was entered from: where leaving the council leads after the battle.</summary>
    public int ReturnScene { get; init; }
    public World.SceneSpawn? ReturnSpawn { get; init; }

    public static int TeamOf(int participant) => participant % 2;

    public bool Equals(CampaignBattlePlan? other) =>
        other is not null && Campaign == other.Campaign && Battlefield == other.Battlefield && Front == other.Front &&
        Side == other.Side && OwnForce == other.OwnForce && EnemyForce == other.EnemyForce && Map == other.Map &&
        Variant == other.Variant && TimeLimitSeconds == other.TimeLimitSeconds && Participants.SequenceEqual(other.Participants) &&
        Sources.SequenceEqual(other.Sources) && Bases.SequenceEqual(other.Bases) && ReturnScene == other.ReturnScene;

    public override int GetHashCode() => HashCode.Combine(Campaign, Front, Map, Variant, Participants.Count);
}

/// <summary>The plans of armed Campaign battles, by the admission the Game side armed for them.</summary>
public static class CampaignBattleRegistry
{
    private static readonly ConcurrentDictionary<(int Character, int Room, long Generation), CampaignBattlePlan> Plans = new();

    public static void Register(BattleAdmission admission, CampaignBattlePlan plan) =>
        Plans[(admission.CharacterId, admission.RoomId, admission.Generation)] = plan;

    public static bool TryGet(BattleAdmission admission, out CampaignBattlePlan plan) =>
        Plans.TryGetValue((admission.CharacterId, admission.RoomId, admission.Generation), out plan!);

    public static void Remove(BattleAdmission admission) =>
        Plans.TryRemove((admission.CharacterId, admission.RoomId, admission.Generation), out _);
}

/// <summary>The 02:06 bootstrap and the stage startup of a Campaign battle (mode 5).</summary>
public static class CampaignBattleCodec
{
    public const byte CampaignMode = 5;
    public const int ConfigurationOffset = 430; // 35 + 393 participant bytes + u16 length
    public const int WorldOffset = ConfigurationOffset + TutorialBattleBootstrapCodec.ConfigurationLength + 2;
    public const int SimulationTicksPerSecond = TutorialBattleBootstrapCodec.SimulationTicksPerSecond;

    private const int WorldTeamsOffset = 0x0A;
    private const int WorldActorRecordsOffset = 0x10;
    private const int WorldActorRecordLength = 13;
    private const int WorldNpcOverridesOffset = 0x1D7;
    private const int WorldNpcOverrideCount = 52;
    private const int WorldNpcOverrideLength = 14;
    private const int WorldModelNameOverridesOffset = 0x4AF;
    private const int WorldBasesOffset = 0x155;
    private const int WorldModelNameOverrideCount = 32;

    public static byte[] BuildBootstrap(int requestId, Character character, ClientWeaponDefinition weapon, CampaignBattlePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var packet = TutorialBattleBootstrapCodec.Build(requestId, character, weapon);
        if (BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(ConfigurationOffset - 2)) != TutorialBattleBootstrapCodec.ConfigurationLength ||
            BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(WorldOffset - 2)) != TutorialBattleBootstrapCodec.WorldLength)
            throw new InvalidOperationException("Battle bootstrap sections moved.");
        BuildConfiguration(plan).CopyTo(packet, ConfigurationOffset);
        if (BattleGearColours.InBattle) BattleGearColours.WriteCampaign(packet, plan);
        if (CampaignGearResist.On) CampaignGearResist.WriteCampaign(packet, plan);
        BuildWorld(weapon.CatalogId, plan).CopyTo(packet, WorldOffset);
        return packet;
    }

    public static byte[] BuildConfiguration(CampaignBattlePlan plan)
    {
        var configuration = new byte[TutorialBattleBootstrapCodec.ConfigurationLength];
        configuration[0] = plan.OwnForce;
        configuration[6] = plan.EnemyForce;
        configuration[16] = CampaignMode;
        configuration[17] = plan.Map;
        configuration[26] = plan.Variant;
        return configuration;
    }

    public static byte[] BuildWorld(ushort weaponCatalogId, CampaignBattlePlan plan)
    {
        var world = new byte[TutorialBattleBootstrapCodec.WorldLength];
        BinaryPrimitives.WriteInt32BigEndian(world, plan.TimeLimitSeconds * SimulationTicksPerSecond);
        world.AsSpan(WorldTeamsOffset, 6).Fill(0xFF);
        for (var index = 0; index < TutorialBattleBootstrapCodec.WorldActorSlotCount; index++)
            BinaryPrimitives.WriteUInt16BigEndian(world.AsSpan(WorldActorRecordsOffset + index * WorldActorRecordLength), weaponCatalogId);
        for (var index = 0; index < WorldNpcOverrideCount; index++)
        {
            var record = world.AsSpan(WorldNpcOverridesOffset + index * WorldNpcOverrideLength, WorldNpcOverrideLength);
            var prototype = index + 2;
            var officer = prototype < 18;
            BinaryPrimitives.WriteUInt16BigEndian(record, 1);
            BinaryPrimitives.WriteUInt16BigEndian(record[2..], checked((ushort)(officer ? 150 + prototype : 172 + (prototype - 18) % 12)));
            BinaryPrimitives.WriteUInt16BigEndian(record[4..], officer ? (ushort)244 : (ushort)222);
            record[10] = 5;
            record[11] = officer ? (byte)2 : (byte)3;
            record[12] = 2;
        }
        // testing.spirits campaign: the base Life and the model of the generals that stand (SpiritCampaign.cs); no other plan has one.
        SpiritCampaign.WriteWorld(world.AsSpan(WorldNpcOverridesOffset, WorldNpcOverrideCount * WorldNpcOverrideLength), plan);
        world.AsSpan(WorldModelNameOverridesOffset, WorldModelNameOverrideCount * 4).Fill(0xFF);
        WriteBases(world.AsSpan(WorldBasesOffset, CampaignMeleeLayouts.MaximumBases * 4), plan.Bases);
        return world;
    }

    /// <summary>World 0x155: four bytes per base: owner, affinity, type and a flag.</summary>
    public static void WriteBases(Span<byte> section, IReadOnlyList<CampaignMeleeBase> bases)
    {
        ArgumentNullException.ThrowIfNull(bases);
        if (section.Length != CampaignMeleeLayouts.MaximumBases * 4 || bases.Count > CampaignMeleeLayouts.MaximumBases)
            throw new ArgumentOutOfRangeException(nameof(bases));
        for (var index = 0; index < CampaignMeleeLayouts.MaximumBases; index++)
        {
            var place = section.Slice(index * 4, 4);
            if (index < bases.Count)
            {
                var item = bases[index];
                place[0] = item.Owner;
                place[1] = (byte)Math.Clamp(item.Affinity, 0, 6);
                place[2] = item.Type;
                place[3] = 0;
            }
            else
            {
                place[0] = 0xFF;
                place[1] = 6;
                place[2] = 0xFF;
                place[3] = 0;
            }
        }
    }

    /// <summary>02:08 answer: only the opening handshake (64:01, 64:06).</summary>
    public static IReadOnlyList<byte[]> BuildOpening() =>
        [Bodyless(BattleOpcode.WorldEventActivation), Bodyless(BattleOpcode.StagePresentation)];

    /// <summary>02:07 answer, after the opening.</summary>
    public static IReadOnlyList<byte[]> BuildPopulation(int sequence, CampaignBattlePlan plan, IEnumerable<CampaignNpcGroup> groups)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var packets = new List<byte[]>
        {
            BuildParticipantSpawn(sequence, 0, plan.Player),
            BuildEvent(sequence, [(31, 7), (0, 7), (0, 7)], 4),
        };
        foreach (var group in groups)
            packets.Add(BuildNpcGroup(sequence, group));
        packets.Add(BuildSimulationActivation(sequence));
        return packets;
    }

    /// <summary>Event 43: the AI bit on every actor that exists; OR-ed in, so it is sent again after new groups.</summary>
    public static byte[] BuildSimulationActivation(int sequence) => BuildEvent(sequence, [(43, 7), (0, 7)], 4);

    /// <summary>Event 33: role 7 bits.</summary>
    public static byte[] BuildRetire(int sequence, byte role)
    {
        if (role is < CampaignNpcPlanner.FirstNpcRole or > CampaignNpcPlanner.LastRole)
            throw new ArgumentOutOfRangeException(nameof(role));
        return BuildEvent(sequence, [(33, 7), (role, 7), (0, 7)], 4);
    }

    /// <summary>Event 6: base 5 bits (at most 19), state 3, the capturing object 10 bits, and four tower flags.</summary>
    public static byte[] BuildBaseState(int sequence, byte baseIndex, byte state, ushort capturer)
    {
        if (baseIndex >= CampaignMeleeLayouts.MaximumBases || state > 4 || capturer >= 0x300)
            throw new ArgumentOutOfRangeException(nameof(baseIndex));
        return BuildEvent(sequence, [(6, 7), (baseIndex, 5), (state, 3), (capturer, 10), (0, 1), (0, 1), (0, 1), (0, 1), (0, 7)], 8);
    }

    /// <summary>Event 6 with the four 1-bit fields filled.</summary>
    public static byte[] BuildBaseState(int sequence, byte baseIndex, byte state, ushort capturer, byte keepBroken)
    {
        if (baseIndex >= CampaignMeleeLayouts.MaximumBases || state > 4 || capturer >= 0x300 || keepBroken > 0xF)
            throw new ArgumentOutOfRangeException(nameof(baseIndex));
        return BuildEvent(sequence, [(6, 7), (baseIndex, 5), (state, 3), (capturer, 10), ((uint)(keepBroken & 1), 1),
            ((uint)((keepBroken >> 1) & 1), 1), ((uint)((keepBroken >> 2) & 1), 1), ((uint)((keepBroken >> 3) & 1), 1), (0, 7)], 8);
    }

    public static byte[] BuildOutcome(byte code)
    {
        if (code is not (1 or 2 or 3 or 4 or 5 or 14 or 15))
            throw new ArgumentOutOfRangeException(nameof(code));
        return [(byte)((ushort)BattleOpcode.TutorialOutcome >> 8), (byte)((ushort)BattleOpcode.TutorialOutcome & 0xFF), code];
    }

    public static CampaignNpcGroup GroupOf(CampaignNpcSource source, byte leaderRole, IReadOnlyList<byte> subordinateRoles)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new CampaignNpcGroup(
            new CampaignMeleeObject(source.ObjectId, source.Prototype, (ushort)source.X, (ushort)source.Z, source.Heading, source.Team),
            leaderRole, subordinateRoles, source.LeaderHealth, source.SubordinateHealth);
    }

    public static byte[] BuildNpcGroup(int sequence, CampaignNpcGroup group)
    {
        ArgumentNullException.ThrowIfNull(group);
        var item = group.Object;
        if (item.ObjectId >= 768 || item.X / 10 > 127 || item.Z / 10 > 127 || item.Heading > 7 ||
            group.SubordinateRoles.Count > 8 || group.LeaderRole is 0 or >= 128 || group.LeaderHealth is 0 or > 1600 ||
            group.CombinedHealth >= 1 << 13)
            throw new ArgumentOutOfRangeException(nameof(group));
        var fields = new List<(uint Value, int Bits)>
        {
            (29, 7), (item.ObjectId, 10), ((uint)(item.X / 10), 7), ((uint)(item.Z / 10), 7),
            (group.CombinedHealth, 13), (group.LeaderHealth, 11), (0, 3), (item.Heading, 3),
        };
        foreach (var role in group.SubordinateRoles)
            fields.Add((role, 8));
        fields.Add((group.LeaderRole, 8));
        for (var unused = group.SubordinateRoles.Count + 1; unused < 9; unused++)
            fields.Add((128, 8));
        fields.Add((0, 7));
        return BuildEvent(sequence, [.. fields], 20);
    }

    /// <summary>
    /// Event 41: item slot 6 bits, kind 6, x and z 13 bits each (the world coordinate / 10, so the action x / 5), flag 1.
    /// </summary>
    public static byte[] BuildItemSpawn(int sequence, byte slot, byte kind, ushort x, ushort z, bool lasting = false)
    {
        if (slot > 63 || kind is 0 or > 32 || x > 7999 || z > 7999)
            throw new ArgumentOutOfRangeException(nameof(slot));
        return BuildEvent(sequence, [(41, 7), (slot, 6), (kind, 6), (x, 13), (z, 13), (lasting ? 1u : 0u, 1), (0, 7)], 8);
    }

    /// <summary>
    /// Event 42: item slot 6, role 8 (at most 153: below 128 an actor role, from 128 the participant role - 128), action 3.
    /// </summary>
    public static byte[] BuildItemPickup(int sequence, byte slot, byte role, byte action = 0)
    {
        if (slot > 63 || role > 153 || action > 7)
            throw new ArgumentOutOfRangeException(nameof(slot));
        return BuildEvent(sequence, [(42, 7), (slot, 6), (role, 8), (action, 3), (0, 7)], 4);
    }

    public static byte[] BuildFlaskUpgrade(int sequence, byte participant, byte type)
    {
        if (participant > 24 || type > 62)
            throw new ArgumentOutOfRangeException(nameof(participant));
        return BuildEvent(sequence, [(1, 7), (participant, 5), (type, 6), (0, 7)], 4);
    }

    /// <summary>Event 22 command 66: copies an empty string over the objective line.</summary>
    public static byte[] BuildClearObjective(int sequence) => BuildEvent(sequence, [(22, 7), (66, 16), (0, 16), (0, 16),
        (0, 16), (0, 16), (0, 16), (0, 16), (0, 16), (0, 16), (0, 7)], 20);

    /// <summary>Event 37: role 7, health 11.</summary>
    public static byte[] BuildHealth(int sequence, byte role, ushort health)
    {
        if (role >= 128 || health > TutorialStageCodec.InitialHealth)
            throw new ArgumentOutOfRangeException(nameof(role));
        return BuildEvent(sequence, [(37, 7), (role, 7), (health, 11), (0, 7)], 4);
    }

    /// <summary>Event 7: the role is defeated.</summary>
    public static byte[] BuildDefeat(int sequence, byte role)
    {
        if (role is 0 or >= 128)
            throw new ArgumentOutOfRangeException(nameof(role));
        return BuildEvent(sequence, [(7, 7), (role, 7), (0, 7)], 4);
    }

    /// <summary>Event 4: the K.O. count of the player's object.</summary>
    public static byte[] BuildKnockoutCount(int sequence, ushort playerObject, ushort count)
    {
        if (playerObject >= 1024 || count >= 1 << 14)
            throw new ArgumentOutOfRangeException(nameof(count));
        return BuildEvent(sequence, [(4, 7), (playerObject, 10), (count, 14), (0, 8), (0, 7)], 8);
    }

    public static byte[] BuildParticipantSpawn(int sequence, int participant, CampaignMeleeObject player)
    {
        ArgumentNullException.ThrowIfNull(player);
        if (participant is < 0 or > 24)
            throw new ArgumentOutOfRangeException(nameof(participant));
        var x = checked((uint)(player.X * 50));
        var z = checked((uint)(player.Z * 50));
        if (x > 0x9C3F || z > 0x9C3F || player.ObjectId >= 1024 || player.Heading > 7)
            throw new ArgumentOutOfRangeException(nameof(player));
        var heading = (uint)((256 + player.Heading * 64) % 512);
        return BuildEvent(sequence,
        [
            (32, 7), ((uint)participant, 5), (player.ObjectId, 10), (1, 1), (TutorialStageCodec.InitialHealth, 11),
            (x, 16), (2048, 12), (z, 16), (heading, 9), (0, 4), (0, 8), (50, 8), ((uint)participant, 7), (0, 7),
        ], 16);
    }

    private static byte[] BuildEvent(int sequence, (uint Value, int Bits)[] fields, int payloadLength)
    {
        var payload = new byte[payloadLength];
        var cursor = 0;
        foreach (var (value, bits) in fields)
        {
            if (bits < 32 && value >= 1u << bits)
                throw new ArgumentOutOfRangeException(nameof(fields));
            for (var bit = 0; bit < bits; bit++, cursor++)
            {
                if (cursor >= payloadLength * 8)
                    throw new InvalidOperationException("Battle event exceeded its wire allocation.");
                if (((value >> bit) & 1) != 0)
                    payload[cursor >> 3] |= (byte)(1 << (cursor & 7));
            }
        }
        var packet = new byte[7 + payloadLength];
        packet[0] = 0x65;
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(1), sequence);
        payload.CopyTo(packet, 7);
        return packet;
    }

    private static byte[] Bodyless(BattleOpcode opcode) => [(byte)((ushort)opcode >> 8), (byte)opcode];
}
