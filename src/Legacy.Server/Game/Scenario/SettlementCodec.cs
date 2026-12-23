using System.Buffers.Binary;

namespace Legacy.Server.Game.Scenario;

public sealed record SettlementBlob
{
    public byte Kind { get; init; }

    public uint Token { get; init; }

    public IReadOnlyList<ushort> ItemPieces { get; init; } = [];

    public uint Honor { get; init; }

    public short FameChange { get; init; }

    public IReadOnlyList<ushort> SupportItems { get; init; } = [];

    public uint CurrentHonor { get; init; }

    public uint RankStartHonor { get; init; }

    public uint NextRankHonor { get; init; }

    public byte ArmoryCapacity { get; init; }

    public byte WardrobeCapacity { get; init; }

    public byte ItemKinds { get; init; }

    public byte StackLimit { get; init; }

    public byte CurrentOre { get; init; }

    public uint Gold { get; init; }

    public ushort QuestId { get; init; }

    public byte Evaluation { get; init; }

    public IReadOnlyList<byte> DomesticLevels { get; init; } = [];

    public IReadOnlyList<byte> DomesticGains { get; init; } = [];

    public IReadOnlyList<byte> TitleBonuses { get; init; } = [];

    public IReadOnlyList<ushort> DomesticExperience { get; init; } = [];

    public IReadOnlyList<uint> ForceLevels { get; init; } = [];
}

/// <summary>
/// The packets of the settlement (S2C 035D / 035A, 035B and 0360) and the client's C2S 0360, each with the length the client's parsers
/// take.
/// </summary>
public static class SettlementCodec
{
    /// <summary>C2S / S2C 035D: the reward panel of script command 45.</summary>
    public const ushort RewardPanel = 0x035D;

    /// <summary>C2S / S2C 035A: the report after a battle (class C, task 160).</summary>
    public const ushort BattleReport = 0x035A;

    /// <summary>C2S / S2C 035B: the inventory after the windows.</summary>
    public const ushort Inventory = 0x035B;

    /// <summary>C2S / S2C 0360: the decisions of the spoils windows.</summary>
    public const ushort Decisions = 0x0360;

    public const ushort LieutenantReport = 0x0362;

    /// <summary>The param of C2S 035B from the base class.</summary>
    public const ushort InventoryParam = 0x00A0;

    /// <summary>C2S 035D, 035A and 035C: opcode and sequence.</summary>
    public const int RequestLength = 6;

    /// <summary>C2S 035B: opcode, sequence, u16 param, u8 0, u32 0.</summary>
    public const int InventoryRequestLength = 13;

    public const int LieutenantReportLength = 8;

    /// <summary>The body of C2S 0360.</summary>
    public const int DecisionsBodyLength = 857;

    /// <summary>The most C2S 0360 carries: u16 length + 8 ≤ 0x820.</summary>
    public const int DecisionsBodyMaximum = 0x820 - 8;

    /// <summary>The blob's most.</summary>
    public const int BlobMaximum = 0xD00;

    /// <summary>The blob without the domestic block and with it: 3035 and 3081 bytes.</summary>
    public const int ShortBlobLength = 3035, LongBlobLength = 3081;

    /// <summary>The domestic block (2696..2741) that a quest evaluation not 0 adds.</summary>
    public const int DomesticBlockLength = 46;

    /// <summary>The most entries of "Items Acquired".</summary>
    public const int MaximumItemPieces = 264;

    /// <summary>The highest Quest Evaluation (7, S).</summary>
    public const byte MaximumEvaluation = 7;

    /// <summary>The smallest body of S2C 035B with a result of 0, and its byte 11, the end of the Armory list.</summary>
    public const int InventoryBodyLength = 4039, ArmoryEndAt = 11;

    /// <summary>The Armory list's end marker.</summary>
    public const byte ArmoryEnd = 0x48;

    /// <summary>The most player records S2C 035B may carry.</summary>
    public const int MaximumInventoryPlayers = 16;

    /// <summary>The decisions' bits and the kinds discarded for room in the body of C2S 0360.</summary>
    public const int DecisionBitsAt = 587, DiscardedKindsAt = 620, TokenEchoAt = 842;

    /// <summary>The last gem (1..5): its Acquire takes the stack 50 and the inventory of 035B.</summary>
    public const ushort LastGem = 5;

    /// <summary>Support items whose domestic multiplier the client takes from the byte after the blob: 54 → 1, 388 → 2.</summary>
    public const ushort ChunQiuAnnals = 54, CompleteSet = 388;

    // ---- the blob's wire offsets
    public const int FirstWordAt = 0, KindAt = 10, TokenAt = 24, LieutenantPromptAt = 1764, LieutenantFoundAt = 1772,
        GearAcquiredAt = 1773, ItemsAcquiredAt = 1821, SupportListAt = 2349, HonorAt = 2367, FameAt = 2553, SupportItemsAt = 2559,
        CurrentHonorAt = 2569, RankStartAt = 2573, NextRankAt = 2577, ArmoryCapacityAt = 2624, WardrobeCapacityAt = 2625,
        ItemKindsAt = 2626, StackLimitAt = 2627, CurrentOreAt = 2628, GoldAt = 2689, QuestIdAt = 2693, EvaluationAt = 2695,
        DomesticLevelsAt = 2696, DomesticGainsAt = 2701, TitleBonusesAt = 2706, DomesticExperienceAt = 2711, ForceLevelsAt = 2721;

    /// <summary>The blob's length for <paramref name="evaluation"/>.</summary>
    public static int BlobLength(byte evaluation) => evaluation == 0 ? ShortBlobLength : LongBlobLength;

    /// <summary>The byte after the blob: 1 with 54 in the first support slot, 2 with 388, else none.</summary>
    public static byte? Multiplier(SettlementBlob blob)
    {
        ArgumentNullException.ThrowIfNull(blob);
        return blob.SupportItems.Count == 0 ? null : blob.SupportItems[0] switch
        {
            ChunQiuAnnals => 1,
            CompleteSet => 2,
            _ => null,
        };
    }

    public static byte[] Blob(SettlementBlob blob)
    {
        Check(blob);
        var bytes = new byte[BlobLength(blob.Evaluation)];
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(FirstWordAt), 1);
        bytes[KindAt] = blob.Kind;
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(TokenAt), blob.Token);
        for (var piece = 0; piece < blob.ItemPieces.Count; piece++)
            BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(ItemsAcquiredAt + 2 * piece), blob.ItemPieces[piece]);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(HonorAt), blob.Honor);
        BinaryPrimitives.WriteInt16BigEndian(bytes.AsSpan(FameAt), blob.FameChange);
        for (var slot = 0; slot < blob.SupportItems.Count; slot++)
            BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(SupportItemsAt + 2 * slot), blob.SupportItems[slot]);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(CurrentHonorAt), blob.CurrentHonor);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(RankStartAt), blob.RankStartHonor);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(NextRankAt), blob.NextRankHonor);
        bytes[ArmoryCapacityAt] = blob.ArmoryCapacity;
        bytes[WardrobeCapacityAt] = blob.WardrobeCapacity;
        bytes[ItemKindsAt] = blob.ItemKinds;
        bytes[StackLimitAt] = blob.StackLimit;
        bytes[CurrentOreAt] = blob.CurrentOre;
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(GoldAt), blob.Gold);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(QuestIdAt), blob.QuestId);
        bytes[EvaluationAt] = blob.Evaluation;
        if (blob.Evaluation != 0)
        {
            for (var skill = 0; skill < 5; skill++)
            {
                bytes[DomesticLevelsAt + skill] = ValueOf(blob.DomesticLevels, skill);
                bytes[DomesticGainsAt + skill] = ValueOf(blob.DomesticGains, skill);
                bytes[TitleBonusesAt + skill] = ValueOf(blob.TitleBonuses, skill);
                BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(DomesticExperienceAt + 2 * skill), ValueOf(blob.DomesticExperience, skill));
                BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(ForceLevelsAt + 4 * skill), ValueOf(blob.ForceLevels, skill));
            }
        }
        return bytes;
    }

    public static byte[] Reply(int sequence, SettlementBlob blob, ushort opcode = RewardPanel)
    {
        CheckReplyOpcode(opcode);
        var body = Blob(blob);
        if (body.Length > BlobMaximum)
            throw new InvalidOperationException($"The settlement blob is {body.Length} bytes; the client takes at most {BlobMaximum}.");
        var multiplier = Multiplier(blob);
        var packet = new byte[12 + body.Length + (multiplier is null ? 0 : 1)];
        BinaryPrimitives.WriteUInt16BigEndian(packet, opcode);
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(2), sequence);
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(6), 0);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(10), (ushort)body.Length);
        body.CopyTo(packet, 12);
        if (multiplier is { } value)
            packet[^1] = value;
        return packet;
    }

    /// <summary>
    /// S2C <paramref name="opcode"/> (035D or 035A) with result −1 and no blob (10 bytes): the panel is retired at once; before its first
    /// window the class B task gives the script back its turn.
    /// </summary>
    public static byte[] Close(int sequence, ushort opcode = RewardPanel)
    {
        CheckReplyOpcode(opcode);
        var packet = new byte[10];
        BinaryPrimitives.WriteUInt16BigEndian(packet, opcode);
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(2), sequence);
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(6), -1);
        return packet;
    }

    /// <summary>S2C 035B with result 0 and the empty inventory body (4049 bytes).</summary>
    public static byte[] EmptyInventory(int sequence)
    {
        var packet = new byte[10 + InventoryBodyLength];
        BinaryPrimitives.WriteUInt16BigEndian(packet, Inventory);
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(2), sequence);
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(6), 0);
        packet[10 + ArmoryEndAt] = ArmoryEnd;
        return packet;
    }

    /// <summary>S2C 0360 with result 0 (10 bytes): the class B task closes its last window.</summary>
    public static byte[] DecisionsAnswer(int sequence)
    {
        var packet = new byte[10];
        BinaryPrimitives.WriteUInt16BigEndian(packet, Decisions);
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(2), sequence);
        return packet;
    }

    public static bool Acquires(ReadOnlySpan<byte> body, int entry)
    {
        if ((uint)entry >= MaximumItemPieces)
            throw new ArgumentOutOfRangeException(nameof(entry), $"An entry of the list is 0..{MaximumItemPieces - 1}.");
        if (body.Length != DecisionsBodyLength)
            throw new ArgumentException($"The body of C2S 0360 is {DecisionsBodyLength} bytes.", nameof(body));
        return (body[DecisionBitsAt + entry / 8] & (1 << (entry % 8))) != 0;
    }

    /// <summary>The token of a body of C2S 0360: body[842..845], wire 24..27 of the blob byte for byte.</summary>
    public static uint TokenOf(ReadOnlySpan<byte> body)
    {
        if (body.Length != DecisionsBodyLength)
            throw new ArgumentException($"The body of C2S 0360 is {DecisionsBodyLength} bytes.", nameof(body));
        return BinaryPrimitives.ReadUInt32BigEndian(body[TokenEchoAt..]);
    }

    /// <summary>The kinds the body names as discarded for room (body[620..839], 110 u16; 0 is no kind).</summary>
    public static IReadOnlyList<ushort> DiscardedKinds(ReadOnlySpan<byte> body)
    {
        if (body.Length != DecisionsBodyLength)
            throw new ArgumentException($"The body of C2S 0360 is {DecisionsBodyLength} bytes.", nameof(body));
        var kinds = new List<ushort>();
        for (var index = 0; index < 110; index++)
        {
            var kind = BinaryPrimitives.ReadUInt16BigEndian(body[(DiscardedKindsAt + 2 * index)..]);
            if (kind != 0)
                kinds.Add(kind);
        }
        return kinds;
    }

    public static int Acquired(int markedPieces, byte stackLimit, int heldInSnapshot)
    {
        if (markedPieces < 0 || markedPieces > MaximumItemPieces)
            throw new ArgumentOutOfRangeException(nameof(markedPieces), $"The marked pieces are 0..{MaximumItemPieces}.");
        if (heldInSnapshot < 0)
            throw new ArgumentOutOfRangeException(nameof(heldInSnapshot), "The held count is not below 0.");
        return Math.Clamp(stackLimit - heldInSnapshot, 0, markedPieces);
    }

    private static void Check(SettlementBlob blob)
    {
        ArgumentNullException.ThrowIfNull(blob);
        if (blob.Evaluation > MaximumEvaluation)
            throw new ArgumentOutOfRangeException(nameof(blob), $"A Quest Evaluation is 0..{MaximumEvaluation}.");
        ArgumentNullException.ThrowIfNull(blob.ItemPieces);
        if (blob.ItemPieces.Count > MaximumItemPieces || blob.ItemPieces.Any(piece => piece == 0))
            throw new ArgumentException($"\"Items Acquired\" takes at most {MaximumItemPieces} pieces, none of them 0 (the list ends there).", nameof(blob));
        ArgumentNullException.ThrowIfNull(blob.SupportItems);
        if (blob.SupportItems.Count > 3)
            throw new ArgumentException("The blob carries three support items.", nameof(blob));
        if (!IsRow(blob.DomesticLevels) || !IsRow(blob.DomesticGains) || !IsRow(blob.TitleBonuses) || !IsRow(blob.DomesticExperience) ||
            !IsRow(blob.ForceLevels))
            throw new ArgumentException("A domestic row of the blob is empty or five values.", nameof(blob));
        if (blob.Evaluation == 0 && (blob.DomesticLevels.Any(value => value != 0) || blob.DomesticGains.Any(value => value != 0) ||
                blob.TitleBonuses.Any(value => value != 0) || blob.DomesticExperience.Any(value => value != 0) ||
                blob.ForceLevels.Any(value => value != 0)))
            throw new ArgumentException("The domestic block is in the blob only with a Quest Evaluation.", nameof(blob));
        // testing.progression retail: a blob with the Honor bar never divides by zero.
        if (Configuration.ProgressionRules.Retail) RankTable.CheckBar(blob);
    }

    private static bool IsRow<T>(IReadOnlyList<T>? row) => row is not null && row.Count is 0 or 5;

    private static T ValueOf<T>(IReadOnlyList<T> row, int index) where T : struct => index < row.Count ? row[index] : default;

    private static void CheckReplyOpcode(ushort opcode)
    {
        if (opcode is not (RewardPanel or BattleReport))
            throw new ArgumentOutOfRangeException(nameof(opcode), "The settlement blob is the reply of 035D or 035A.");
    }
}
