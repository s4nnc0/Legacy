using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Battle.Split;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Game;

namespace Legacy.Server.Battle;

/// <summary>The Loom colours of the worn gear in a PvP battle and in a Campaign battle (testing.gearColours battle).</summary>
public static class BattleGearColours
{
    /// <summary>The colour bytes of the participant record: wire 254..258.</summary>
    public const int RecordColoursOffset = 254;

    /// <summary>Torso, head, arms, legs, cape: the order of the gear ids at wire 244..253.</summary>
    public const int WireLength = 5;

    /// <summary>The highest colour.</summary>
    public const byte MaximumColour = 3;

    private static GearColoursTestingRule _rule = GearColoursTestingRule.Off;

    public static GearColoursTestingRule Rule => _rule;

    /// <summary>The PvP launch freezes the colours and every bootstrap writes them (testing.gearColours battle).</summary>
    public static bool InBattle => _rule == GearColoursTestingRule.Battle;

    public static void Use(GearColoursTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException("testing.gearColours is not one of its values.");
        _rule = rule;
    }

    /// <summary>The start line of the battle part of testing.gearColours.</summary>
    public static string StartLine(GearColoursTestingRule rule) =>
        $"Loom colours in battle: {rule} (" + (rule == GearColoursTestingRule.Battle
            ? "the launch of an Arena, Melee or Mock battle and the 080A confirm of a Campaign battle freeze the colours the town draws " +
              "on the worn torso, head, arms, legs and cape; every bootstrap carries them in record wire 254..258, in this process and in " +
              "the separate battle process (LinkLoadout.GearColours, CreateSoloMessage.GearColours), so every player of the battle sees them"
            : "no colour is frozen at a launch; a battle in the separate battle process shows every worn piece in its own colour") +
          ").";

    /// <summary>The colour selectors of the appearance: bytes 12..16 (<see cref="GameWireCodec.BuildAppearancePayload"/>).</summary>
    public const int AppearanceColoursOffset = 12;

    /// <summary>
    /// The five colours of the appearance's selectors in wire order (torso, head, arms, legs, cape), each above 3 as 0; null when every one
    /// is 0.
    /// </summary>
    public static byte[]? ColoursOf(ReadOnlySpan<byte> selectors)
    {
        if (selectors.Length != WireLength)
            throw new ArgumentException($"The appearance has {WireLength} colour selectors.", nameof(selectors));
        var wire = new byte[WireLength];
        var dyed = false;
        for (var piece = 0; piece < WireLength; piece++)
        {
            if (selectors[piece] is 0 or > MaximumColour)
                continue;
            wire[piece] = selectors[piece];
            dyed = true;
        }
        return dyed ? wire : null;
    }

    /// <summary>
    /// The launch's loadout with the colours the town draws on its frozen character (<see cref="ColoursOf"/> of the appearance's
    /// selectors); the loadout as it is when none is coloured.
    /// </summary>
    public static ParticipantLoadout? WithColours(ParticipantLoadout? loadout)
    {
        if (loadout is null)
            return null;
        var character = loadout.Character;
        var appearance = GameWireCodec.BuildAppearancePayload(character);
        if (ColoursOf(appearance.AsSpan(AppearanceColoursOffset, WireLength)) is not { } colours)
            return loadout;
        ConsoleLog.Info($"Arena launch: {character.Name} wears dyed gear: colours {Convert.ToHexString(colours)} (torso, head, arms, " +
            $"legs, cape; pieces {character.TorsoEquipmentId}/{character.HeadEquipmentId}/{character.ArmsEquipmentId}/" +
            $"{character.LegsEquipmentId}/{character.CapeEquipmentId}).");
        return loadout with { GearColours = colours };
    }

    /// <summary>The frozen colours into the participant record (wire 254..258); nothing without them.</summary>
    public static void WriteWire(Span<byte> record, ParticipantLoadout? loadout)
    {
        if (loadout?.GearColours is not { Length: WireLength } colours || record.Length < RecordColoursOffset + WireLength)
            return;
        for (var piece = 0; piece < WireLength; piece++)
            record[RecordColoursOffset + piece] = colours[piece] <= MaximumColour ? colours[piece] : (byte)0;
    }

    /// <summary>The colours on the link: a copy, null for none (no key in the JSON).</summary>
    public static byte[]? ToLink(byte[]? colours) => colours is null ? null : (byte[])colours.Clone();

    /// <summary>
    /// The colours from the link (absent = none); <see cref="InvalidDataException"/> for another length or a colour above 3.
    /// </summary>
    public static byte[]? Of(byte[]? link) => link is null ? null
        : IsColours(link) ? (byte[])link.Clone()
        : throw new InvalidDataException($"The gear colours hold {WireLength} bytes of 0..{MaximumColour}.");

    /// <summary>The refusal of a CreateMatch whose loadout carries colours no dye gives; null when absent or in range.</summary>
    public static string? Refusal(LinkLoadout loadout, string name)
    {
        ArgumentNullException.ThrowIfNull(loadout);
        if (loadout.GearColours is { } colours && !IsColours(colours))
            return $"{name}.Loadout.GearColours: " + (colours.Length == WireLength ? Convert.ToHexString(colours) : $"{colours.Length} bytes") +
                $" ({WireLength} bytes of 0..{MaximumColour})";
        return null;
    }

    private static bool IsColours(byte[] colours) => colours.Length == WireLength && colours.All(colour => colour <= MaximumColour);

    // ---- The Campaign battle of the separate battle process

    /// <summary>
    /// The one participant record of a Campaign bootstrap: packet 35 (the 33-byte header, then its big-endian u16 length 393,
    /// <see cref="TutorialBattleBootstrapCodec"/>), so its colours are packet 289..293.
    /// </summary>
    public const int CampaignRecordOffset = CampaignBattleCodec.ConfigurationOffset - 2 - TutorialBattleBootstrapCodec.ParticipantLength;

    private static readonly ConditionalWeakTable<CampaignBattlePlan, byte[]> CampaignColours = new();

    /// <summary>
    /// The 080A confirm's CreateSolo with the colours the town draws on the launching character (<see cref="ColoursOf"/> of its
    /// appearance's selectors 12..16).
    /// </summary>
    public static CreateSoloMessage WithColours(CreateSoloMessage message, Character character)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(character);
        var selectors = GameWireCodec.BuildAppearancePayload(character).AsSpan(AppearanceColoursOffset, WireLength);
        if (ColoursOf(selectors) is not { } frozen)
            return message;
        ConsoleLog.Info($"Campaign launch: {character.Name} wears dyed gear: colours {Convert.ToHexString(frozen)} (torso, head, arms, " +
            $"legs, cape; pieces {character.TorsoEquipmentId}/{character.HeadEquipmentId}/{character.ArmsEquipmentId}/" +
            $"{character.LegsEquipmentId}/{character.CapeEquipmentId}).");
        return message with { GearColours = frozen };
    }

    /// <summary>
    /// The refusal of a CreateSolo whose colours no dye gives (another length, a colour above 3), named by its field as every bound of
    /// <see cref="LinkPveLimits.Check"/>; null when absent or in range.
    /// </summary>
    public static string? Refusal(CreateSoloMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (message.GearColours is { } colours && !IsColours(colours))
            return "GearColours: " + (colours.Length == WireLength ? Convert.ToHexString(colours) : $"{colours.Length} bytes") +
                $" ({WireLength} bytes of 0..{MaximumColour})";
        return null;
    }

    /// <summary>The colours of a Campaign battle created in this process, kept with its plan (a copy); nothing for none.</summary>
    public static void Attach(CampaignBattlePlan plan, byte[]? colours)
    {
        if (plan is null || colours is null)
            return;
        CampaignColours.AddOrUpdate(plan, (byte[])colours.Clone());
    }

    /// <summary>The attached colours of the plan into the Campaign bootstrap's record (packet 289..293), each above 3 as 0.</summary>
    public static void WriteCampaign(byte[] packet, CampaignBattlePlan plan)
    {
        if (packet is null || plan is null)
            return;
        if (!CampaignColours.TryGetValue(plan, out var colours))
            return;
        if (colours.Length != WireLength || packet.Length != TutorialBattleBootstrapCodec.PacketLength ||
            BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(CampaignRecordOffset - 2)) != TutorialBattleBootstrapCodec.ParticipantLength)
            return;
        for (var piece = 0; piece < WireLength; piece++)
            packet[CampaignRecordOffset + RecordColoursOffset + piece] = colours[piece] > MaximumColour ? (byte)0 : colours[piece];
    }
}
