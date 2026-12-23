using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Battle.Split;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Game;
using Legacy.Server.Persistence;

namespace Legacy.Server.Battle;

/// <summary>The worn gear's element resistance in a Campaign battle (testing.campaignGearResist on).</summary>
public static class CampaignGearResist
{
    /// <summary>The one participant record of a Campaign bootstrap: packet 35.</summary>
    public const int RecordOffset = CampaignBattleCodec.ConfigurationOffset - 2 - TutorialBattleBootstrapCodec.ParticipantLength;

    /// <summary>The resistance of the record: wire 57..71 (head, torso, arms, legs, cape: type, level, bars).</summary>
    public const int WireOffset = ArenaBattleCodec.RecordResistOffset;

    private const int CapeOffset = (GearResist.Pieces - 1) * 3;

    private static readonly ConditionalWeakTable<CampaignBattlePlan, byte[]> Frozen = new();

    public static CampaignGearResistTestingRule Rule { get; private set; }

    /// <summary>The 080A confirm freezes the resistance and every Campaign bootstrap carries it (testing.campaignGearResist on).</summary>
    public static bool On => Rule == CampaignGearResistTestingRule.On;

    public static void Use(CampaignGearResistTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException("testing.campaignGearResist must be off or on.");
        Rule = rule;
    }

    /// <summary>The start line of testing.campaignGearResist.</summary>
    public static string StartLine(CampaignGearResistTestingRule rule, GearResistTestingRule resist, GearElementTestingRule element) =>
        rule == CampaignGearResistTestingRule.On
            ? "Campaign gear resistance: On (the 080A confirm of a Campaign battle freezes the resistance a PvP launch would give the " +
              "character: the worn pieces' built-in elements, and under gearElement on their Loom elements, levels and bars; its Campaign " +
              "bootstrap carries them in record wire 57..71, in this process and in the separate battle process (CreateSoloMessage.GearResist); " +
              "the victim's own client evades an element by them; the Campaign damage reads no element" +
              (resist == GearResistTestingRule.Off ? "; no effect: gearResist is off"
                  : element == GearElementTestingRule.On ? "" : "; gearElement is off: the built-in elements only") + ")."
            : "Campaign gear resistance: Off (the Campaign record carries no gear resistance).";

    /// <summary>
    /// The resistance of the character's worn pieces as the PvP launch composes it (<see cref="ArenaProtocol.WithGear"/>,
    /// <see cref="GearCrafts.WithResist"/>): 15 bytes, or null when testing.gearResist is off or every byte is 0.
    /// </summary>
    public static byte[]? Freeze(Character character, IGameRepository repository)
    {
        ArgumentNullException.ThrowIfNull(character);
        ArgumentNullException.ThrowIfNull(repository);
        if (ArenaProtocol.GearResistRule == GearResistTestingRule.Off)
            return null;
        ushort[] worn = [character.HeadEquipmentId, character.TorsoEquipmentId, character.ArmsEquipmentId, character.LegsEquipmentId,
            character.CapeEquipmentId];
        var resist = GearCrafts.InBattle ? WithLines(character, worn, repository) : GearResist.Of(worn);
        var wire = new byte[GearResist.WireLength];
        resist.WriteWire(wire);
        if (!wire.AsSpan().ContainsAnyExcept((byte)0))
            return null;
        ConsoleLog.Info($"Campaign launch: {character.Name} wears gear resistance {Convert.ToHexString(wire)} " +
            "(head, torso, arms, legs, cape: type, level, bars).");
        return wire;
    }

    private static GearResist WithLines(Character character, ushort[] worn, IGameRepository repository)
    {
        try
        {
            return GearCrafts.ResistOf(worn, GearCraftStore.Of(repository, character.AccountId, character.Id));
        }
        catch (Exception failure) when (failure is IOException or InvalidDataException or TimeoutException or InvalidOperationException or System.Data.Common.DbException)
        {
            ConsoleLog.Warning($"Campaign launch: the Loom lines of {character.Name} were not read ({failure.GetType().Name}); the built-in " +
                "elements stay.");
            return GearResist.Of(worn);
        }
    }

    /// <summary>
    /// The resistance of a Campaign battle, kept with its plan (a copy); null or a wire out of bounds removes what the plan held.
    /// </summary>
    public static void Attach(CampaignBattlePlan plan, byte[]? wire)
    {
        if (plan is null)
            return;
        if (wire is null || !Valid(wire))
        {
            Frozen.Remove(plan);
            return;
        }
        Put(plan, wire);
    }

    private static void Put(CampaignBattlePlan plan, byte[] wire) => Frozen.AddOrUpdate(plan, (byte[])wire.Clone());

    /// <summary>The CreateSolo with the resistance kept with the town's plan (a copy); the same instance when none is kept.</summary>
    public static CreateSoloMessage WithResist(CreateSoloMessage message, CampaignBattlePlan plan)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (plan is null || !Frozen.TryGetValue(plan, out var wire))
            return message;
        return message with { GearResist = (byte[])wire.Clone() };
    }

    /// <summary>
    /// The refusal of a CreateSolo whose resistance no worn piece gives, named by its field as every bound of
    /// <see cref="LinkPveLimits.Check"/>; null when absent or within bounds.
    /// </summary>
    public static string? Refusal(CreateSoloMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (message.GearResist is not { } wire || Valid(wire))
            return null;
        return "GearResist: " + (wire.Length == GearResist.WireLength ? Convert.ToHexString(wire) : $"{wire.Length} bytes") +
            " (15 bytes: type 0..5, level 0..5, bars 0..5 a piece; a type with a level; no cape)";
    }

    /// <summary>Whether <paramref name="wire"/> is a resistance a worn piece can give: 15 bytes.</summary>
    public static bool Valid(ReadOnlySpan<byte> wire)
    {
        if (wire.Length != GearResist.WireLength)
            return false;
        for (var piece = 0; piece < GearResist.Pieces - 1; piece++)
            if (!PieceValid(wire.Slice(piece * 3, 3)))
                return false;
        return wire[CapeOffset] == 0 && wire[CapeOffset + 1] == 0 && wire[CapeOffset + 2] == 0;
    }

    private static bool PieceValid(ReadOnlySpan<byte> triple) =>
        triple[0] <= GearCraftLine.MaximumElementType && triple[1] <= GearCraftLine.MaximumElementLevel && triple[2] <= GearCraftLine.MaximumBars &&
        (triple[0] == 0) == (triple[1] == 0) && (triple[1] != 0 || triple[2] == 0);

    /// <summary>
    /// The resistance kept with the plan into the Campaign bootstrap's record (packet 92..106): each piece within bounds as kept, any other
    /// as 000000, the cape 000000.
    /// </summary>
    public static void WriteCampaign(byte[] packet, CampaignBattlePlan plan)
    {
        if (packet is null || plan is null || !Frozen.TryGetValue(plan, out var wire) || wire.Length != GearResist.WireLength)
            return;
        if (packet.Length != TutorialBattleBootstrapCodec.PacketLength ||
            BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(RecordOffset - 2)) != TutorialBattleBootstrapCodec.ParticipantLength)
            return;
        var record = packet.AsSpan(RecordOffset + WireOffset, GearResist.WireLength);
        for (var piece = 0; piece < GearResist.Pieces - 1; piece++)
        {
            var triple = wire.AsSpan(piece * 3, 3);
            if (PieceValid(triple))
                triple.CopyTo(record[(piece * 3)..]);
            else
                record.Slice(piece * 3, 3).Clear();
        }
        record.Slice(CapeOffset, 3).Clear();
    }
}
