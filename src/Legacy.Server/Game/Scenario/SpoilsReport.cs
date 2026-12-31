using System.Buffers.Binary;
using Legacy.Server.Configuration;
using Legacy.Server.Domain;

namespace Legacy.Server.Game.Scenario;

public static partial class SpoilsReport
{
    // ---- the blob's wire offsets, beside FirstBattleReport's
    public const int ClassAt = 12, OutcomeAt = 13, CoinFlagsAt = FirstBattleReport.CoinFlagsAt, CoinsAt = FirstBattleReport.CoinsAt;

    /// <summary>Wire 12 of a quest battle: 2 (Novice); 0 Veteran, 3 Musou.</summary>
    public const byte QuestClass = 2;

    /// <summary>Wire 13: 0 a won battle (a quest battle's goal and its time limit both, the Results' "Success").</summary>
    public const byte Victory = 0;

    /// <summary>The Wang Mang Coins of 574 and 545 and of 546.</summary>
    public const int Coins574 = 1, Coins545 = 1, Coins546 = 3;

    /// <summary>The most Old Coin entries of a blob and the coin ids.</summary>
    public const int MaximumCoinPieces = 9;

    /// <summary>The most different item kinds a spoils list carries.</summary>
    public const int MaximumItemKinds = 16;

    /// <summary>The Wardrobe's capacity a part: 5.</summary>
    public const byte WardrobeCapacity = 5;

    /// <summary>Item 55 (Warring States): with it as the battle's support item the spoils stay whatever the end.</summary>
    public const ushort WarringStates = 55;

    public const byte Draw = 2, Defeat = 3, DefeatOther = 4, FailedQuest = 6;

    public const byte NoviceClass = 2;

    /// <summary>
    /// Whether a report keeps its spoils: a victory always; a failed quest never; a draw or a defeat with Warring States in the support
    /// slot, or in the class Novice / Training.
    /// </summary>
    public static bool Keeps(byte outcome, byte resultClass, bool warringStates) => outcome switch
    {
        0 or 1 => true,
        FailedQuest => false,
        Draw or Defeat or DefeatOther => warringStates || resultClass == NoviceClass,
        _ => false,
    };

    public static bool Keeps(QuestBattleRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return Keeps(record.ResultOutcome, record.ResultClass ?? QuestClass, record.SupportItem == WarringStates);
    }

    /// <summary>The Wang Mang Coins a quest battle leaves; none for any other quest.</summary>
    public static IReadOnlyList<ushort> CoinsOf(ushort questId) => questId switch
    {
        574 => Repeat(FirstBattleReport.WangMangCoin, Coins574),
        545 => Repeat(FirstBattleReport.WangMangCoin, Coins545),
        546 => Repeat(FirstBattleReport.WangMangCoin, Coins546),
        _ => [],
    };

    /// <summary>
    /// Whether a quest battle's record waits for its House report (retail only; the First Battle's is
    /// <see cref="FirstBattleReport.ReportPending"/>).
    /// </summary>
    public static bool QuestPending(CharacterProgress? progress) => PendingRecord(progress) is not null;

    /// <summary>Whether any House report waits: the own 03:0F's field 16 = 1.</summary>
    public static bool AnyPending(CharacterProgress? progress) => FirstBattleReport.ReportPending(progress) || QuestPending(progress);

    /// <summary>The oldest quest record that waits for its House report, or null (under off always null).</summary>
    public static QuestBattleRecord? PendingRecord(CharacterProgress? progress)
    {
        if (!ProgressionRules.Retail || progress?.QuestBattles is not { Count: > 0 } records)
            return null;
        foreach (var record in records)
            if (record is { Reported: false })
                return record;
        return null;
    }

    public static IReadOnlyList<ushort> DrawnItems(QuestBattleRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var kinds = new List<ushort>();
        var counts = new Dictionary<ushort, int>();
        foreach (var piece in Keeps(record) ? record.Spoils ?? [] : [])
        {
            if (!Takes(piece))
                continue;
            if (!counts.ContainsKey(piece))
            {
                if (kinds.Count == MaximumItemKinds)
                    continue;
                kinds.Add(piece);
                counts[piece] = 0;
            }
            counts[piece]++;
        }
        var pieces = new List<ushort>();
        foreach (var kind in kinds)
            for (var count = 0; count < counts[kind] && pieces.Count < SettlementCodec.MaximumItemPieces; count++)
                pieces.Add(kind);
        return pieces.AsReadOnly();
    }

    public static IReadOnlyList<ushort> DrawnCoins(QuestBattleRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return (Keeps(record) ? record.Coins ?? [] : []).Where(coin => coin is > 0 and <= CharacterProgress.OldCoinKinds).Take(MaximumCoinPieces).ToArray();
    }

    /// <summary>
    /// Whether the spoils windows take <paramref name="itemId"/>: a gem, Ore, or a row of the item table (1..936; table 6 of
    /// LoadData/4003/0000.bin).
    /// </summary>
    public static bool Takes(ushort itemId) =>
        SpoilsRules.IsGem(itemId) || itemId == ForgeRules.Ore || SettlementProtocol.IsListable(itemId);

    /// <summary>The content of the First Battle's report.</summary>
    public static ReportContent FirstBattle(Character character, CharacterProgress progress, CharacterEconomy? economy)
    {
        ArgumentNullException.ThrowIfNull(character);
        ArgumentNullException.ThrowIfNull(progress);
        return new ReportContent
        {
            Name = character.Name, CharacterId = character.Id, Origin = character.Origin,
            Kind = FirstBattleReport.ReportKind, Class = 0, Outcome = Victory, QuestId = 0,
            Knockouts = progress.FirstBattleKnockouts, Honor = FirstBattleHonor.BattleHonor, RowHonor = FirstBattleHonor.BattleHonor,
            CurrentHonor = progress.Honor, Status = progress.Status, WardrobeCapacity = 0,
            CurrentOre = OreOf(economy), Coins = Repeat(FirstBattleReport.WangMangCoin, FirstBattleReport.CoinCount),
        };
    }

    /// <summary>The content of a quest battle's report.</summary>
    public static ReportContent Quest(Character character, CharacterProgress progress, QuestBattleRecord record, CharacterEconomy? economy,
        Battle.ClientWeaponCatalog weapons) => Quest(character, progress, record, economy, weapons, ClientGearCatalog.Empty);

    /// <summary>The content of a quest battle's report with its gear.</summary>
    public static ReportContent Quest(Character character, CharacterProgress progress, QuestBattleRecord record, CharacterEconomy? economy,
        Battle.ClientWeaponCatalog weapons, ClientGearCatalog gear)
    {
        ArgumentNullException.ThrowIfNull(character);
        ArgumentNullException.ThrowIfNull(progress);
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(weapons);
        return new ReportContent
        {
            Name = character.Name, CharacterId = character.Id, Origin = character.Origin,
            Kind = record.Mode, Class = record.ResultClass ?? QuestClass, Outcome = record.ResultOutcome, QuestId = record.QuestId,
            SupportItem = record.SupportItem,
            Knockouts = record.Knockouts, Withdrawals = record.Withdrawals, Occupied = record.Occupied, Upgrades = record.Upgrades,
            Honor = record.Honor, RowHonor = Battle.RetailItemEffects.ResultsHonor(record.AwardedHonor),
            CurrentHonor = (uint)Math.Min(uint.MaxValue, (ulong)record.HonorBase + record.AwardedHonor), Status = progress.Status,
            WardrobeCapacity = WardrobeCapacity, CurrentOre = OreOf(economy), Items = DrawnItems(record), Coins = DrawnCoins(record),
            Weapons = [.. DrawnWeaponCopies(record, progress.Status, weapons).Select(weapon => WeaponRecord(weapon.Definition, weapon.Copy))],
            Gear = RetailWardrobe.DrawnGear(record, character, progress.Status, gear),
        };
    }

    public static byte[] Blob(ReportContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(content.Coins);
        if (content.Coins.Count > MaximumCoinPieces || content.Coins.Any(coin => coin is 0 or > CharacterProgress.OldCoinKinds))
            throw new ArgumentException($"A report carries at most {MaximumCoinPieces} coins, ids 1..{CharacterProgress.OldCoinKinds}.", nameof(content));
        ArgumentNullException.ThrowIfNull(content.Weapons);
        if (content.Weapons.Count > MaximumWeapons || content.Weapons.Any(record => record is not { Length: WeaponRecordLength } ||
                BinaryPrimitives.ReadUInt16BigEndian(record) is 0 or >= WeaponTableRows || !Battle.ParticipantLoadout.IsPlayerWeapon(BinaryPrimitives.ReadUInt16BigEndian(record))))
            throw new ArgumentException($"A report carries at most {MaximumWeapons} weapons, A15 records of player weapons below {WeaponTableRows}.", nameof(content));
        ArgumentNullException.ThrowIfNull(content.Gear);
        if (content.Gear.Count > RetailWardrobe.MaximumGear || content.Gear.Any(id => RetailWardrobe.PartOf(id) is null || id == 0))
            throw new ArgumentException($"A report carries at most {RetailWardrobe.MaximumGear} gear pieces, none 0, each of a part.", nameof(content));
        var (start, next) = FirstBattleReport.HonorBand(content.Status, content.CurrentHonor);
        var settlement = new SettlementBlob
        {
            Kind = content.Kind,
            ItemPieces = content.Items,
            Honor = content.Honor,
            CurrentHonor = content.CurrentHonor,
            RankStartHonor = start,
            NextRankHonor = next,
            ArmoryCapacity = (byte)(ArmorySlots.Active ? ArmorySlots.Capacity : Battle.ClientWeaponCatalog.ArmoryStorageCapacity),
            WardrobeCapacity = content.WardrobeCapacity,
            ItemKinds = RetailHouse.ItemTypes,
            StackLimit = ItemStacks.WireMaximum,
            CurrentOre = content.CurrentOre,
            QuestId = content.QuestId,
            // The battle's support item in slot 0 only: 55 there keeps the spoils.
            SupportItems = content.SupportItem == 0 ? [] : [content.SupportItem],
        };
        RankTable.CheckBar(settlement);
        var blob = SettlementCodec.Blob(settlement);
        blob[ClassAt] = content.Class;
        blob[OutcomeAt] = content.Outcome;
        WriteRow(blob.AsSpan(FirstBattleReport.RowAt, FirstBattleReport.RowLength), content);
        blob[FirstBattleReport.PlayersArgumentAt] = FirstBattleReport.PlayersArgument;
        for (var weapon = 0; weapon < content.Weapons.Count; weapon++)
            content.Weapons[weapon].CopyTo(blob, WeaponsAt + WeaponRecordLength * weapon);
        // "Gear Acquired": 16 × {u16 id, u8 colour}, one after another (the first 0 ends the list), the colour 0.
        for (var piece = 0; piece < content.Gear.Count; piece++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(blob.AsSpan(RetailWardrobe.GearAt + 3 * piece), content.Gear[piece]);
            blob[RetailWardrobe.GearAt + 3 * piece + 2] = 0;
        }
        for (var coin = 0; coin < content.Coins.Count; coin++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(blob.AsSpan(CoinsAt + 2 * coin), content.Coins[coin]);
            blob[CoinFlagsAt + coin] = FirstBattleReport.CoinFlag;
        }
        blob[FirstBattleReport.DurabilityShownAt] = FirstBattleReport.DurabilityShown;
        blob[FirstBattleReport.DurabilityChangeAt] = unchecked((byte)FirstBattleReport.DurabilityChange);
        blob[FirstBattleReport.DurabilityKindAt] = 0;
        BinaryPrimitives.WriteUInt16BigEndian(blob.AsSpan(FirstBattleReport.DurabilityMessageAt), 0);
        blob[FirstBattleReport.DurabilitySlotAt] = 0;
        blob[FirstBattleReport.ElementChangeAt] = 0;
        blob[FirstBattleReport.ElementChangeAgainAt] = 0;
        blob[FirstBattleReport.SecondSlotAt] = FirstBattleReport.NoSecondWeapon;
        return blob;
    }

    /// <summary>
    /// The First Battle's blob through the one builder (equal to <see cref="FirstBattleReport.BuildReportBlob"/> byte for byte).
    /// </summary>
    public static byte[] Blob573(Character character, CharacterProgress progress, CharacterEconomy? economy) =>
        Blob(FirstBattle(character, progress, economy));

    /// <summary>The Results row as 13:02 writes it (FirstBattleResultsCodec.BuildData, QuestResults.BuildData).</summary>
    private static void WriteRow(Span<byte> row, ReportContent content)
    {
        var written = 0;
        foreach (var rune in Login.CharacterNames.Wire(content.Name ?? "").EnumerateRunes())
        {
            if (written + rune.Utf8SequenceLength >= FirstBattleReport.RowNameLength)
                break;
            written += rune.EncodeToUtf8(row[written..]);
        }
        BinaryPrimitives.WriteInt32BigEndian(row[FirstBattleReport.RowIdAt..], content.CharacterId);
        BinaryPrimitives.WriteInt16BigEndian(row[FirstBattleReport.RowOriginAt..], SafeLook.Origin(content.Origin));
        BinaryPrimitives.WriteUInt16BigEndian(row[FirstBattleReport.RowKnockoutsAt..], content.Knockouts);
        row[FirstBattleReport.RowKnockoutsAt + 2] = 0;
        row[FirstBattleReport.RowKnockoutsAt + 3] = content.Withdrawals;
        row[FirstBattleReport.RowKnockoutsAt + 4] = content.Occupied;
        row[FirstBattleReport.RowKnockoutsAt + 5] = content.Upgrades;
        row[FirstBattleHonor.ResultsHonorOffset] = content.RowHonor;
        row[FirstBattleHonor.ResultsPlaceOffset] = FirstBattleHonor.FirstPlace;
    }

    private static byte OreOf(CharacterEconomy? economy) => (byte)Math.Clamp(economy?.QuantityOf(ForgeRules.Ore) ?? 0, 0, byte.MaxValue);

    private static ushort[] Repeat(ushort value, int count) => Enumerable.Repeat(value, count).ToArray();
}

/// <summary>The values of one House report (<see cref="SpoilsReport.Blob"/>): what the client draws and what its 035F gives.</summary>
public sealed record ReportContent
{
    public string Name { get; init; } = "";
    public int CharacterId { get; init; }
    public short Origin { get; init; }

    /// <summary>Wire 10: the battle's mode (the byte 0 of its 13:02, 9 for the First Battle and the quest battles).</summary>
    public byte Kind { get; init; }

    /// <summary>Wire 12: the class (0 Veteran, 2 Novice, 3 Musou).</summary>
    public byte Class { get; init; }

    /// <summary>Wire 13: the outcome (0 / 1 a victory, 2 a draw, 3 / 4 a defeat, 6 a failed quest).</summary>
    public byte Outcome { get; init; }

    /// <summary>Wire 2559: the battle's support item (0 none).</summary>
    public ushort SupportItem { get; init; }

    /// <summary>Wire 2693: the quest, 0 for none.</summary>
    public ushort QuestId { get; init; }

    public ushort Knockouts { get; init; }
    public byte Withdrawals { get; init; }
    public byte Occupied { get; init; }
    public byte Upgrades { get; init; }

    /// <summary>Wire 2367: the battle's Honor.</summary>
    public uint Honor { get; init; }

    /// <summary>The row's Honor (+55).</summary>
    public byte RowHonor { get; init; }

    /// <summary>Wire 2569: "Current Honor" (the bar's current).</summary>
    public uint CurrentHonor { get; init; }

    /// <summary>The Status the bar's band is read for.</summary>
    public byte Status { get; init; }

    public byte WardrobeCapacity { get; init; }
    public byte CurrentOre { get; init; }

    /// <summary>"Items Acquired": one entry a piece.</summary>
    public IReadOnlyList<ushort> Items { get; init; } = [];

    /// <summary>Old Coins: one entry a coin.</summary>
    public IReadOnlyList<ushort> Coins { get; init; } = [];

    /// <summary>"Weapons Acquired"</summary>
    public IReadOnlyList<byte[]> Weapons { get; init; } = [];

    /// <summary>"Gear Acquired": the catalog id of each piece (colour 0).</summary>
    public IReadOnlyList<ushort> Gear { get; init; } = [];
}
