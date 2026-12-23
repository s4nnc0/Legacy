using System.Buffers.Binary;
using Legacy.Server.Domain;

namespace Legacy.Server.Game.Scenario;

/// <summary>
/// S2C 035B with result 0 after the report's windows under <see cref="Configuration.ProgressionTestingRule.Retail"/>: the character's
/// snapshot the spoils windows count against.
/// </summary>
public static class SpoilsInventory
{
    /// <summary>The held gems and item kinds of the snapshot: lowest id first, gems at most 5, kinds at most 110.</summary>
    public static (IReadOnlyList<ItemStack> Gems, IReadOnlyList<ItemStack> Items) Held(CharacterEconomy? economy)
    {
        var items = (economy?.Items ?? []).Where(item => item is { Quantity: > 0 }).OrderBy(item => item.ItemId).ToArray();
        return (items.Where(item => SpoilsRules.IsGem(item.ItemId)).Take(FirstBattleReport.GemSlots).ToArray(),
            items.Where(item => SpoilsRules.IsKind(item.ItemId)).Take(FirstBattleReport.ItemSlots).ToArray());
    }

    /// <summary>The packet: the echoed <paramref name="sequence"/>, result 0 and the body.</summary>
    public static byte[] Build(int sequence, ReadOnlySpan<byte> header, IReadOnlyList<byte[]> records, IReadOnlyList<ItemStack> gems,
        IReadOnlyList<ItemStack> items, IReadOnlyList<OldCoinStack> coins) => Build(sequence, header, records, gems, items, coins, null);

    /// <summary>
    /// The packet with the Wardrobe's five groups <paramref name="wardrobe"/> (<see cref="RetailWardrobe.Groups"/>'s bytes; null: empty).
    /// </summary>
    public static byte[] Build(int sequence, ReadOnlySpan<byte> header, IReadOnlyList<byte[]> records, IReadOnlyList<ItemStack> gems,
        IReadOnlyList<ItemStack> items, IReadOnlyList<OldCoinStack> coins, byte[]? wardrobe)
    {
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(gems);
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(coins);
        if (header.Length != OfficerBonus.HeaderLength)
            throw new ArgumentException($"The header is {OfficerBonus.HeaderLength} bytes.", nameof(header));
        if (records.Count > FirstBattleReport.MaximumArmoryRecords || records.Any(record => record is null || record.Length != ArmoryWireCodec.RecordLength) ||
            records.Select(record => record[0]).Distinct().Count() != records.Count || records.Any(record => record[0] >= FirstBattleReport.MaximumArmoryRecords))
            throw new ArgumentException($"The Armory records are 44 bytes each, slots 0..{FirstBattleReport.MaximumArmoryRecords - 1} once.", nameof(records));
        if (gems.Count > FirstBattleReport.GemSlots || gems.Any(gem => !SpoilsRules.IsGem(gem.ItemId)))
            throw new ArgumentException($"The snapshot carries at most {FirstBattleReport.GemSlots} gems (1..5).", nameof(gems));
        if (items.Count > FirstBattleReport.ItemSlots || items.Any(item => !SpoilsRules.IsKind(item.ItemId)))
            throw new ArgumentException($"The snapshot carries at most {FirstBattleReport.ItemSlots} item kinds above 5, not Ore.", nameof(items));
        if (coins.Count > CharacterProgress.OldCoinKinds)
            throw new ArgumentException($"The Old Coins are at most {CharacterProgress.OldCoinKinds} kinds.", nameof(coins));
        var end = records.Count < FirstBattleReport.MaximumArmoryRecords;
        var body = new List<byte>(SettlementCodec.InventoryBodyLength + records.Count * ArmoryWireCodec.RecordLength);
        body.AddRange(new byte[FirstBattleReport.HeaderAt]);
        body.AddRange(header.ToArray());
        foreach (var record in records)
            body.AddRange(record);
        if (end)
            body.Add(SettlementCodec.ArmoryEnd);
        body.Add(0);
        body.AddRange(new byte[3]);
        var wardrobeLength = FirstBattleReport.WardrobeParts * (1 + FirstBattleReport.WardrobeRows * 8);
        if (wardrobe is not null && wardrobe.Length != wardrobeLength)
            throw new ArgumentException($"The Wardrobe is {wardrobeLength} bytes.", nameof(wardrobe));
        body.AddRange(wardrobe ?? new byte[wardrobeLength]);
        Slots(body, gems, FirstBattleReport.GemSlots);
        Slots(body, items, FirstBattleReport.ItemSlots);
        body.Add(0);
        for (var slot = 0; slot < CharacterProgress.OldCoinKinds; slot++)
        {
            var coin = slot < coins.Count ? coins[slot] : null;
            body.Add((byte)((coin?.CoinId ?? 0) >> 8));
            body.Add((byte)(coin?.CoinId ?? 0));
            body.Add((byte)Math.Clamp(coin?.Count ?? 0, 0, byte.MaxValue));
        }
        var expected = SettlementCodec.InventoryBodyLength + records.Count * ArmoryWireCodec.RecordLength - (end ? 0 : 1);
        if (body.Count != expected || body.Count < SettlementCodec.InventoryBodyLength)
            throw new InvalidOperationException($"The 035B body is {body.Count} bytes.");
        var packet = new byte[10 + body.Count];
        BinaryPrimitives.WriteUInt16BigEndian(packet, SettlementCodec.Inventory);
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(2), sequence);
        body.CopyTo(packet, 10);
        return packet;
    }

    public static byte[] Of(int sequence, ReadOnlySpan<byte> header, IReadOnlyList<byte[]> records, CharacterEconomy? economy,
        IReadOnlyList<OldCoinStack>? coins) => Of(sequence, header, records, economy, coins, null);

    /// <summary>
    /// The snapshot with the owned gear's five groups <paramref name="wardrobe"/> (<see cref="RetailWardrobe.GroupsOf"/>; null: none).
    /// </summary>
    public static byte[] Of(int sequence, ReadOnlySpan<byte> header, IReadOnlyList<byte[]> records, CharacterEconomy? economy,
        IReadOnlyList<OldCoinStack>? coins, (Character Character, ushort[][] Groups)? wardrobe)
    {
        var (gems, items) = Held(economy);
        return Build(sequence, header, records, gems, items, coins ?? [],
            wardrobe is { } owned ? RetailWardrobe.Groups(owned.Character, owned.Groups) : null);
    }

    private static void Slots(List<byte> body, IReadOnlyList<ItemStack> held, int slots)
    {
        for (var slot = 0; slot < slots; slot++)
        {
            var item = slot < held.Count ? held[slot] : null;
            body.Add((byte)((item?.ItemId ?? 0) >> 8));
            body.Add((byte)(item?.ItemId ?? 0));
            body.Add((byte)Math.Clamp(item?.Quantity ?? 0, 0, byte.MaxValue));
        }
    }
}
