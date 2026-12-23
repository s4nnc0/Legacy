using System.Buffers.Binary;
using Legacy.Server.Domain;
using Legacy.Server.Game;

namespace Legacy.Server.Battle;

/// <summary>One player of an Arena battle: participant index p (team p % 2), the authored object it spawns at.</summary>
public sealed record ArenaParticipant(int Index, int AccountId, int CharacterId, string Name, byte Force, ushort WeaponId,
    CampaignMeleeObject Spawn, int SourceScene, World.SceneSpawn? SourceSpawn, long GameConnectionId)
{
    public int Team => Index % 2;

    /// <summary>The equipment frozen at the launch; <see cref="WeaponId"/> is its weapon.</summary>
    public ParticipantLoadout? Loadout { get; init; }
}

/// <summary>
/// What a PvP battle is played on: the battle mode, the map (wire 17), the melee type (wire 26, 5 Confront), the time limit and the map's
/// bases (world 0x155).
/// </summary>
public sealed record ArenaRules(string Name, byte Mode, byte Map, byte Variant, int TimeLimitSeconds,
    IReadOnlyList<CampaignMeleeBase> Bases)
{
    /// <summary>The NPC groups of the layout (field groups and garrisons, <see cref="CampaignNpcPlanner.Plan"/>).</summary>
    public IReadOnlyList<CampaignNpcSource> Sources { get; init; } = [];

    /// <summary>The scene objects of the map and variant (LoadData/0002/0300.bin, <see cref="BattleSceneObjects"/>).</summary>
    public IReadOnlyList<BattleSceneObject> SceneObjects { get; init; } = [];

    /// <summary>The room's battlefield row: the Results title is layout 0x13EB + it.</summary>
    public byte Battlefield { get; init; }

    /// <summary>The battle layouts, for the garrison of a captured base (<see cref="CampaignGarrisons.Rebuild"/>).</summary>
    public CampaignMeleeLayouts? Layouts { get; init; }

    /// <summary>The room's Forces (configuration wire 7 / 8) of a battle launched with one team (testing.roomStart anyTeam).</summary>
    public (byte First, byte Second)? RoomForces { get; init; }

    public byte? Objective { get; init; }

    /// <summary>The room's Judgment with the objective.</summary>
    public byte? Judgment { get; init; }

    public byte RetreatPowerup { get; init; } = ArenaWireCodec.RetreatPowerupRemain;

    public static ArenaRules Arena { get; } = new("Arena", ArenaBattleCodec.ArenaMode, ArenaBattleCodec.Map,
        ArenaBattleCodec.Variant, ArenaBattleCodec.TimeLimitSeconds, []);
}

/// <summary>
/// The 02:06 bootstrap and the world events of an Arena battle (mode 16, map 17 Shui Xian Village, variant 5 Confront: layout entry 141).
/// </summary>
public static partial class ArenaBattleCodec
{
    public const byte ArenaMode = 16;
    public const byte Map = ArenaWireCodec.ShuiXianVillage;
    public const byte Variant = ArenaWireCodec.ConfrontVariant;
    public const int ParticipantCountOffset = 32;
    public const int FirstRecordOffset = 35;
    public const int RecordLength = TutorialBattleBootstrapCodec.ParticipantLength;
    public const int RecordFlagsOffset = 44;
    public const int RecordTeamOffset = 48;
    public const int RecordDatabaseIdOffset = 115;
    public const int RecordSelectedIdOffset = 119;
    public const int RecordSpecialItemOffset = 20;

    /// <summary>Record wire 24..37: the seven s16 stats of the worn gear (<see cref="GearStats.WriteWire"/>).</summary>
    public const int RecordGearOffset = 24;

    /// <summary>
    /// Record wire 57..71: the worn pieces' element type, level and bars, three bytes a piece (<see cref="GearResist"/>).
    /// </summary>
    public const int RecordResistOffset = 57;
    public const int MaximumParticipants = 8;
    public const int RoleCount = 8;
    private const int WorldActorRecordsOffset = 0x10;
    private const int WorldActorRecordLength = 13;

    /// <summary>The time limit, in the world section as 60-Hz ticks.</summary>
    public const int TimeLimitSeconds = ArenaWireCodec.ArenaSeconds;

    public static byte RoleOf(int viewer, int participant) =>
        (byte)(((participant - viewer) % RoleCount + RoleCount) % RoleCount);

    /// <summary>The participant a viewer's role 0..7 stands for.</summary>
    public static int ParticipantOf(int viewer, byte role) => (viewer + role) % RoleCount;

    public sealed record Entry(ArenaParticipant Participant, Character Character, ClientWeaponDefinition Weapon);

    public static byte[] BuildBootstrap(int requestId, IReadOnlyList<Entry> entries, byte firstForce, byte secondForce,
        IReadOnlyList<CampaignMeleeObject> objects, ArenaRules? rules = null)
    {
        rules ??= ArenaRules.Arena;
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(objects);
        if (entries.Count is 0 or > MaximumParticipants || entries.Select(entry => entry.Participant.Index).Distinct().Count() != entries.Count)
            throw new ArgumentOutOfRangeException(nameof(entries));
        var ordered = entries.OrderBy(entry => entry.Participant.Index).ToArray();
        for (var team = 0; team < 2; team++)
        {
            var indexes = ordered.Where(entry => entry.Participant.Team == team).Select(entry => entry.Participant.Index).ToArray();
            for (var slot = 0; slot < indexes.Length; slot++)
                if (indexes[slot] != slot * 2 + team)
                    throw new ArgumentException("Participant indexes must follow the record order.", nameof(entries));
        }
        var first = TutorialBattleBootstrapCodec.Build(requestId, ordered[0].Character, ordered[0].Weapon);
        var writer = new List<byte>(first.Length + (ordered.Length - 1) * (RecordLength + 2));
        writer.AddRange(first.AsSpan(0, ParticipantCountOffset).ToArray());
        writer.Add((byte)ordered.Length);
        foreach (var entry in ordered)
        {
            var single = entry == ordered[0] ? first : TutorialBattleBootstrapCodec.Build(requestId, entry.Character, entry.Weapon);
            var record = single.AsSpan(FirstRecordOffset, RecordLength).ToArray();
            record[RecordFlagsOffset] = 1;
            record[RecordTeamOffset] = (byte)entry.Participant.Team;
            BinaryPrimitives.WriteInt32BigEndian(record.AsSpan(RecordDatabaseIdOffset), entry.Character.Id);
            BinaryPrimitives.WriteInt32BigEndian(record.AsSpan(RecordSelectedIdOffset), entry.Character.Id);
            if (entry.Participant.Loadout is { SpecialItemId: not 0 } loadout)
                BinaryPrimitives.WriteUInt16BigEndian(record.AsSpan(RecordSpecialItemOffset), loadout.SpecialItemId);
            if (entry.Participant.Loadout is { Gear.IsZero: false } worn)
                GearStats.WriteWire(record.AsSpan(RecordGearOffset, GearStats.WireLength), worn.Gear);
            if (entry.Participant.Loadout is { Resist.IsEmpty: false } resisting)
                resisting.Resist.WriteWire(record.AsSpan(RecordResistOffset, GearResist.WireLength));
            // The copy's element: wire 54..56 and 290.
            if (ArenaMatch.WeaponElementOn && WeaponImbue.Of(entry.Participant.Loadout) is { Type: > 0 } imbue) imbue.WriteWire(record);
            // The Loom colours: wire 254..258.
            if (BattleGearColours.InBattle) BattleGearColours.WriteWire(record, entry.Participant.Loadout);
            LieutenantBlock.WriteTo(record, LieutenantBlock.ForBattle(entry.Participant.Loadout?.Lieutenant, rules));
            // The copy's emblems: wire 284 / 285.
            if (WeaponEmblems.On) WeaponEmblems.WriteWire(record, entry.Participant.Loadout);
            writer.Add(RecordLength >> 8);
            writer.Add(RecordLength & 0xFF);
            writer.AddRange(record);
        }
        writer.Add(TutorialBattleBootstrapCodec.ConfigurationLength >> 8);
        writer.Add(TutorialBattleBootstrapCodec.ConfigurationLength & 0xFF);
        writer.AddRange(BuildConfiguration(firstForce, secondForce, rules));
        writer.Add(TutorialBattleBootstrapCodec.WorldLength >> 8);
        writer.Add(TutorialBattleBootstrapCodec.WorldLength & 0xFF);
        writer.AddRange(BuildWorld(ordered, firstForce, secondForce, objects, rules));
        return writer.ToArray();
    }

    public static byte[] BuildConfiguration(byte firstForce, byte secondForce, ArenaRules? rules = null)
    {
        rules ??= ArenaRules.Arena;
        var configuration = new byte[TutorialBattleBootstrapCodec.ConfigurationLength];
        configuration[0] = firstForce;
        configuration[6] = secondForce;
        configuration[16] = rules.Mode;
        configuration[17] = rules.Map;
        configuration[26] = rules.Variant;
        configuration[MeleeTypeOffset] = ConfrontMeleeType;
        configuration[RetreatPowerupOffset] = rules.RetreatPowerup;
        configuration[JudgmentOffset] = ArenaWireCodec.JudgmentCommanderKnockouts;
        if (rules.Objective is { } objective) configuration[MeleeTypeOffset] = objective;
        if (rules.Judgment is { } judgment) configuration[JudgmentOffset] = judgment;
        return configuration;
    }

    /// <summary>Configuration wire of the melee type.</summary>
    public const int MeleeTypeOffset = 33;

    /// <summary>Configuration wire of Retreat Powerup.</summary>
    public const int RetreatPowerupOffset = 38;

    /// <summary>Configuration wire of Judgment.</summary>
    public const int JudgmentOffset = 39;

    /// <summary>Melee type 5 (table 8, 316 "Confront").</summary>
    public const byte ConfrontMeleeType = 5;

    /// <summary>
    /// World section of the Campaign battle (time limit, -1 team names, authored NPC defaults, no bases), with the weapon of each
    /// participant in its own actor record.
    /// </summary>
    public static byte[] BuildWorld(IReadOnlyList<Entry> entries, byte firstForce, byte secondForce,
        IReadOnlyList<CampaignMeleeObject> objects, ArenaRules? rules = null)
    {
        rules ??= ArenaRules.Arena;
        var plan = new CampaignBattlePlan(0, ArenaWireCodec.TerrainSelection, 0, 0, firstForce, secondForce, rules.Map,
            rules.Variant, objects, rules.TimeLimitSeconds) { Bases = rules.Bases };
        var world = CampaignBattleCodec.BuildWorld(entries[0].Weapon.CatalogId, plan);
        MeleeFakeCamps.Unowned(world, rules.Bases);
        if (IsStrongholdArena(rules)) StrongholdArenaOfficers(world, rules); else
        if (HasOfficerLife(rules))
        {
            NameFieldOfficers(world);
            WriteOfficerLife(world, rules.Layouts);
            OfficerLifeBars.WriteClientLife(world, OfficerLifeBars.ShortFor(rules));
        }
        foreach (var entry in entries)
        {
            BinaryPrimitives.WriteUInt16BigEndian(
                world.AsSpan(WorldActorRecordsOffset + entry.Participant.Index * WorldActorRecordLength), entry.Weapon.CatalogId);
            entry.Participant.Loadout?.Temper.WriteTo(
                world.AsSpan(WorldActorRecordsOffset + entry.Participant.Index * WorldActorRecordLength + 2, WeaponTemperRecord.Length));
        }
        return world;
    }

    /// <summary>The first leader selector of a Force's named officers.</summary>
    public const int OfficerSelectorBase = 184;

    /// <summary>
    /// The officers of a melee (the world's NPC records of prototypes 18..53, type 3; world 0x1D7, 14 bytes each) as the Force's named
    /// officers.
    /// </summary>
    internal static void NameFieldOfficers(byte[] world)
    {
        for (var prototype = 18; prototype <= 53; prototype++)
            BinaryPrimitives.WriteUInt16BigEndian(world.AsSpan(0x1D7 + (prototype - 2) * 14 + 2),
                (ushort)(OfficerSelectorBase + (prototype - 18) % 12));
    }

    /// <summary>The officers' base Life in the world records of prototypes 2..53.</summary>
    internal static void WriteOfficerLife(byte[] world, CampaignMeleeLayouts? layouts)
    {
        for (var prototype = 2; prototype <= 53; prototype++)
        {
            var record = world.AsSpan(0x1D7 + (prototype - 2) * 14, 14);
            var data = layouts is not null && layouts.TryGetPrototype((ushort)prototype, out var known)
                ? known
                : new CampaignMeleePrototype((ushort)prototype, 1, record[10], record[11]);
            var life = Math.Min(CampaignNpcPlanner.HealthOf(data).Leader, (ushort)1600);
            BinaryPrimitives.WriteUInt16BigEndian(record, life);
        }
    }

    /// <summary>An officer's bodyguards hold one 400-Life layer.</summary>
    public const ushort OfficerGuardLife = 400;

    /// <summary>A melee battle (not the Arena): its world names the field officers and carries their Life.</summary>
    public static bool HasOfficerLife(ArenaRules rules) => BattleLayoutRandomizer.UsesFieldFeatures(rules) && rules.Mode != ArenaMode;

    /// <summary>The Confront's NPC sources with <see cref="OfficerGuardLife"/> for the bodyguards of officers (prototypes 2..53).</summary>
    public static IReadOnlyList<CampaignNpcSource> WithOfficerGuards(IReadOnlyList<CampaignNpcSource> sources) =>
        sources.Select(source => source.Prototype is >= 2 and <= 53 && source.GroupSize > 1
            ? source with { SubordinateHealth = OfficerGuardLife }
            : source).ToArray();

    /// <summary>Event 22 command 67.</summary>
    public static Events ConditionsLine(Events events, ushort index) =>
        events.Add((22, 7), (67, 16), (index, 16), (0, 16), (0, 16), (0, 16), (0, 16), (0, 16), (0, 16), (0, 16));

    public const ushort ConfrontConditions = 94;

    /// <summary>A class-65 packet of several events: 0x65, the sequence, two zero bytes, the LSB-first fields, event 0.</summary>
    public sealed partial class Events
    {
        private readonly List<(uint Value, int Bits)> _fields = [];
        public int Count { get; private set; }

        public Events Add(params (uint Value, int Bits)[] fields)
        {
            foreach (var (value, bits) in fields)
            {
                if (bits is <= 0 or > 32 || bits < 32 && value >= 1u << bits)
                    throw new ArgumentOutOfRangeException(nameof(fields));
                _fields.Add((value, bits));
            }
            Count++;
            return this;
        }

        public Events AddRaw(uint id, byte role, ReadOnlySpan<byte> source, int bitOffset, int bitCount)
        {
            if (_lean) return AddRawChunked(id, role, source, bitOffset, bitCount);
            if (ChunkedRaw) return AddRawChunked(id, role, source, bitOffset, bitCount);
            Add((id, 7), (role, 7));
            Count--;
            for (var index = 0; index < bitCount; index++)
            {
                var bit = bitOffset + index;
                _fields.Add(((uint)((source[bit >> 3] >> (bit & 7)) & 1), 1));
            }
            Count++;
            return this;
        }

        /// <summary>A whole event placed before every other event of the packet.</summary>
        public Events Prepend(params (uint Value, int Bits)[] fields)
        {
            if (_lean) return PrependLean(fields);
            foreach (var (value, bits) in fields)
                if (bits is <= 0 or > 32 || bits < 32 && value >= 1u << bits)
                    throw new ArgumentOutOfRangeException(nameof(fields));
            _fields.InsertRange(0, fields);
            Count++;
            return this;
        }

        /// <summary>Fields that continue the last event (not a new event).</summary>
        public Events Append(params (uint Value, int Bits)[] fields)
        {
            Add(fields);
            Count--;
            return this;
        }

        public byte[] Build(int sequence)
        {
            if (_lean) return BuildLean(sequence);
            var bits = _fields.Sum(field => field.Bits) + 7;
            var payload = new byte[(bits + 7) / 8];
            var cursor = 0;
            foreach (var (value, count) in _fields)
                for (var bit = 0; bit < count; bit++, cursor++)
                    if (((value >> bit) & 1) != 0)
                        payload[cursor >> 3] |= (byte)(1 << (cursor & 7));
            var packet = new byte[7 + payload.Length];
            packet[0] = 0x65;
            BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(1), sequence);
            payload.CopyTo(packet, 7);
            return packet;
        }
    }

    public static Events Spawn(Events events, int participant, CampaignMeleeObject spawn, ushort health, byte role)
    {
        ArgumentNullException.ThrowIfNull(spawn);
        if (participant is < 0 or > 24 || role >= 128 || health > 0x640)
            throw new ArgumentOutOfRangeException(nameof(participant));
        return events.Add((32, 7), ((uint)participant, 5), (spawn.ObjectId, 10), (1, 1), (health, 11),
            ((uint)(spawn.X * 50), 16), (2048, 12), ((uint)(spawn.Z * 50), 16), ((uint)((256 + spawn.Heading * 64) % 512), 9),
            (0, 4), (0, 8), (50, 8), (role, 7));
    }

    /// <summary>Event 31: the recipient owns this role; role 0 is its player.</summary>
    public static Events Authorize(Events events, byte role) => events.Add((31, 7), (role, 7));

    /// <summary>Event 30: the role now belongs to that participant.</summary>
    public static Events Handover(Events events, byte participant, byte role) =>
        participant <= 24 && role < 128 ? events.Add((30, 7), (participant, 5), (role, 7))
            : throw new ArgumentOutOfRangeException(nameof(participant));

    /// <summary>S2C event 68: the two counters a client puts at the head of each of its packets.</summary>
    public static (uint Value, int Bits)[] ClockFields(int participant, uint frame, uint time) =>
        participant is >= 0 and <= 24 && frame < 1u << 17 && time < 1u << 17
            ? [(68, 7), ((uint)participant, 5), (frame, 17), (time, 17)]
            : throw new ArgumentOutOfRangeException(nameof(participant));

    /// <summary>C2S event 26 body: x 14, z 14, heading 9, movement angle 9, camera angle 9 (then motion 8, flag 1).</summary>
    public const int MovementBits = 14 + 14 + 9 + 9 + 9;

    /// <summary>
    /// S2C event 10: role 7, x 14 and z 14 (x 8 = the world position), heading 9, movement angle 9 (0x1FF none), camera angle 9, 2 bits
    /// (bit 0 moves the actor to its role record).
    /// </summary>
    public static Events RelayMovement(Events events, byte role, ReadOnlySpan<byte> payload, int bodyOffset)
    {
        if (events.IsLean) return events.RawThenLean(10, role, payload, bodyOffset, MovementBits, 0, 2);
        events.AddRaw(10, role, payload, bodyOffset, MovementBits);
        return events.Append((0, 2));
    }

    /// <summary>C2S event 25 body after the role: x and z now, x and z of the goal, 14 bits each (world / 8).</summary>
    public const int PathBits = 4 * 14;

    /// <summary>S2C event 55: role 7, four 14-bit coordinates, 2 bits.</summary>
    public static Events RelayPath(Events events, byte role, ReadOnlySpan<byte> payload, int bodyOffset)
    {
        if (events.IsLean) return events.RawThenLean(55, role, payload, bodyOffset + 7, PathBits, 0, 2);
        events.AddRaw(55, role, payload, bodyOffset + 7, PathBits);
        return events.Append((0, 2));
    }

    /// <summary>S2C event 36 from C2S event 15.</summary>
    public static Events RelayFacing(Events events, byte role, ReadOnlySpan<byte> payload, int bodyOffset) =>
        events.AddRaw(36, role, payload, bodyOffset + 7, 9 + 7 + 8);

    /// <summary>Event 43: the AI bit on every owned actor.</summary>
    public static Events Activate(Events events) => events.Add((43, 7));

    /// <summary>Event 37: role 7, absolute Life 11.</summary>
    public static Events Health(Events events, byte role, ushort health) =>
        role < 128 && health <= 0x640 ? events.Add((37, 7), (role, 7), (health, 11)) : throw new ArgumentOutOfRangeException(nameof(role));

    /// <summary>Event 7: the role falls; for role 0 the local player is defeated.</summary>
    public static Events Defeat(Events events, byte role) =>
        role < 128 ? events.Add((7, 7), (role, 7)) : throw new ArgumentOutOfRangeException(nameof(role));

    /// <summary>Event 4: the K.O. count of an object.</summary>
    public static Events Knockouts(Events events, ushort objectId, ushort count) =>
        objectId < 1024 && count < 1 << 14 ? events.Add((4, 7), (objectId, 10), (count, 14), (0, 8))
            : throw new ArgumentOutOfRangeException(nameof(count));

    public static Events Revive(Events events, CampaignMeleeObject spawn, byte mode = 0)
    {
        ArgumentNullException.ThrowIfNull(spawn);
        var x = (uint)Math.Clamp((spawn.X - 5) / 10, 0, 0x4F);
        var z = (uint)Math.Clamp((spawn.Z - 5) / 10, 0, 0x4F);
        return events.Add((28, 7), (x, 7), (z, 7), ((uint)(spawn.Heading & 7), 3), ((uint)(mode & 7), 3));
    }

    public static Events Withdraw(Events events, int participant, byte value = 0) =>
        participant is >= 0 and <= 24 && value <= 7 ? events.Add((19, 7), ((uint)participant, 5), (value, 3))
            : throw new ArgumentOutOfRangeException(nameof(participant));

    /// <summary>Event 16 sets the object's last attacker.</summary>
    public static Events LastAttacker(Events events, ushort objectId, ushort attackerObjectId) =>
        objectId <= 0x2FF && attackerObjectId <= NoAttacker ? events.Add((16, 7), (objectId, 10), (attackerObjectId, 10))
            : throw new ArgumentOutOfRangeException(nameof(objectId));

    /// <summary>The attacker value of event 16 that names no object.</summary>
    public const ushort NoAttacker = 0x300;

    public static Events DestroySceneObject(Events events, byte sceneObject, ushort destroyer) =>
        destroyer <= NoAttacker ? events.Add((46, 7), (sceneObject, 8), (destroyer, 10))
            : throw new ArgumentOutOfRangeException(nameof(destroyer));

    public static Events Rearm(Events events, ushort objectId, byte value = 0) =>
        objectId <= 0x2FF && value <= 7 ? events.Add((15, 7), (objectId, 10), (value, 3))
            : throw new ArgumentOutOfRangeException(nameof(objectId));

    public static Events SceneHealth(Events events, byte sceneObject, ushort health) =>
        health <= 0x640 ? events.Add((3, 7), (sceneObject, 8), (health, 11)) : throw new ArgumentOutOfRangeException(nameof(health));

    public static Events Acknowledge(Events events) => events.Add((72, 7));

    public static Events TroopReserve(Events events, byte baseIndex, byte value) =>
        baseIndex < 20 && value <= 100 ? events.Add((8, 7), (baseIndex, 5), (value, 7))
            : throw new ArgumentOutOfRangeException(nameof(baseIndex));

    /// <summary>The reserve the server keeps a Troops base at before every re-arm.</summary>
    public const byte TroopBaseReserve = 60;

    public static Events Target(Events events, byte actor) =>
        actor <= 0x80 ? events.Add((2, 7), (actor, 8)) : throw new ArgumentOutOfRangeException(nameof(actor));

    /// <summary>Event 56: the target scene object.</summary>
    public static Events SceneTarget(Events events, ushort sceneObject) =>
        sceneObject <= 0x100 ? events.Add((56, 7), (sceneObject, 9)) : throw new ArgumentOutOfRangeException(nameof(sceneObject));

    /// <summary>The ceiling of event 47's value.</summary>
    public const uint ClockMaximumTicks = 0x34BC0;

    public static Events SetClock(Events events, uint ticks) =>
        ticks <= ClockMaximumTicks ? events.Add((47, 7), (ticks, 18)) : throw new ArgumentOutOfRangeException(nameof(ticks));

    /// <summary>
    /// Event 22 command 73: a line of LoadData/4001 table 33 (0x20FFBE + argument 0) about an object with the object and the local player
    /// as its parameters, written to the CHAT LOG.
    /// </summary>
    public const ushort ChatMessageCommand = 73;

    /// <summary>Event 22 command <see cref="ChatMessageCommand"/>.</summary>
    public static Events BattleMessage(Events events, ushort index, ushort objectId) =>
        objectId <= 0x2FF ? events.Add((22, 7), (ChatMessageCommand, 16), (index, 16), ((uint)(objectId >> 8), 16), ((uint)(objectId & 0xFF), 16),
            (0, 16), (0, 16), (0, 16), (0, 16), (0, 16)) : throw new ArgumentOutOfRangeException(nameof(objectId));

    /// <summary>Event 39: a role's whole status, role 7 bits and 23 flag bits, each flag set or cleared.</summary>
    public static Events Status(Events events, byte role, uint flags) =>
        role < 0x80 && flags < 1u << 23 ? events.Add((39, 7), (role, 7), (flags, 23))
            : throw new ArgumentOutOfRangeException(nameof(flags));

    /// <summary>Event 49: a battle shout, id 6 bits (below 0x25), the speaker's participant 5 bits.</summary>
    public static Events Shout(Events events, byte shout, byte participant) =>
        shout < 0x25 && participant < 0x19 ? events.Add((49, 7), (shout, 6), (participant, 5))
            : throw new ArgumentOutOfRangeException(nameof(shout));

    /// <summary>Event 50: a chat line, channel 4 bits (not 9), the speaker 5 bits, 0x138 bytes.</summary>
    public static Events Chat(Events events, byte channel, byte participant, ReadOnlySpan<byte> text)
    {
        if (channel is 9 or > 15 || participant >= 0x19 || text.Length != 0x138)
            throw new ArgumentOutOfRangeException(nameof(channel));
        events.Add((50, 7), (channel, 4), (participant, 5));
        var bytes = new (uint Value, int Bits)[text.Length];
        for (var index = 0; index < text.Length; index++)
            bytes[index] = (text[index], 8);
        return events.Append(bytes);
    }

    public static Events BaseMeter(Events events, byte baseIndex, byte value) =>
        baseIndex < 20 && value <= 8 ? events.Add((17, 7), (baseIndex, 5), (value, 4))
            : throw new ArgumentOutOfRangeException(nameof(baseIndex));

    public static Events LeaderDown(Events events, ushort objectId) =>
        objectId < 0x300 ? events.Add((63, 7), (objectId, 10)) : throw new ArgumentOutOfRangeException(nameof(objectId));

    public static Events GroupDefeated(Events events, ushort objectId) =>
        objectId < 0x300 ? events.Add((20, 7), (objectId, 10)) : throw new ArgumentOutOfRangeException(nameof(objectId));

    /// <summary>Event 38: role 7, Musou gauge 10.</summary>
    public static Events Musou(Events events, byte role, ushort value) =>
        value <= BattleMusouGauge.WireMaximum ? events.Add((38, 7), (role, 7), (value, 10)) : throw new ArgumentOutOfRangeException(nameof(value));

    /// <summary>Event 64: the pending Musou motion may start.</summary>
    public static Events ApproveMusou(Events events) => events.Add((64, 7));

    public static Events ReleaseMusouHold(Events events) => events.Add((90, 7));

    /// <summary>Relay of a client action report.</summary>
    public static Events Relay(Events events, byte clientEvent, byte role, ReadOnlySpan<byte> payload, int bodyOffset)
    {
        if (events.IsLean) return events.RelayLean(clientEvent, role, payload, bodyOffset);
        const int common = 113;
        switch (clientEvent)
        {
            case 11:
                return events.AddRaw(35, role, payload, bodyOffset + 7, common - 7);
            case 12:
                return events.AddRaw(51, role, payload, bodyOffset + 7, common - 7);
            case 10:
            {
                events.AddRaw(34, role, payload, bodyOffset + 7, common - 7);
                var extras = bodyOffset + common;
                var flag = ReadBits(payload, extras, 1);
                events.Add((ReadBits(payload, extras + 1, 9), 9), (ReadBits(payload, extras + 10, 9), 9),
                    (ReadBits(payload, extras + 19, 12), 12), (ReadBits(payload, extras + 31, 7), 7),
                    (ReadBits(payload, extras + 38, 8), 8), (flag, 1), (0, 2));
                return events;
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(clientEvent));
        }
    }

    /// <summary>64:02 then, after the Terminal delay, 64:03 and 64:04 (as the Campaign battle's end).</summary>
    public static byte[] BuildOutcome(byte code) => CampaignBattleCodec.BuildOutcome(code);

    internal static uint ReadBits(ReadOnlySpan<byte> source, int offset, int count)
    {
        uint value = 0;
        for (var index = 0; index < count; index++)
        {
            var bit = offset + index;
            if (((source[bit >> 3] >> (bit & 7)) & 1) != 0)
                value |= 1u << index;
        }
        return value;
    }

    /// <summary>One event of a client report: its id and where its body lies in the payload.</summary>
    public readonly record struct ClientEvent(byte Id, int BodyOffset, int BodyLength);

    /// <summary>The events of a client payload, with the bounds of ClientWorldEventCodec.</summary>
    public static bool TryReadEvents(ReadOnlySpan<byte> payload, out List<ClientEvent> events)
    {
        events = [];
        var lengths = ClientWorldEventCodec.SupportedEventBodyBitLengths;
        var total = payload.Length * 8;
        var cursor = 0;
        while (total - cursor >= 6)
        {
            var id = ReadBits(payload, cursor, 6);
            cursor += 6;
            if (id == 0)
                return total - cursor < 8 && ReadBits(payload, cursor, total - cursor) == 0;
            if (id >= lengths.Length || lengths[(int)id] > total - cursor)
                return false;
            events.Add(new ClientEvent((byte)id, cursor, lengths[(int)id]));
            cursor += lengths[(int)id];
        }
        return false;
    }
}
