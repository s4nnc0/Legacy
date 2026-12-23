using System.Buffers.Binary;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game.Scenario;

public static class SpoilsRules
{
    /// <summary>The held kinds the report allows.</summary>
    public const int ItemKinds = RetailHouse.ItemTypes;

    /// <summary>The stack of an item that is neither a gem nor Ore.</summary>
    public const int Stack = RetailSheet.StackMaximum;

    /// <summary>The most of one gem and of Ore.</summary>
    public const int GemMaximum = ItemStacks.GemMaximum, OreMaximum = 255;

    /// <summary>The kinds C2S 035F names as discarded for room: body[620..839], 110 u16.</summary>
    public const int DiscardedKinds = 110;

    /// <summary>Whether <paramref name="itemId"/> is a gem (1..5).</summary>
    public static bool IsGem(ushort itemId) => itemId is >= 1 and <= SettlementCodec.LastGem;

    /// <summary>Whether <paramref name="itemId"/> is held as an item kind of the bag.</summary>
    public static bool IsKind(ushort itemId) => itemId > SettlementCodec.LastGem && itemId != ForgeRules.Ore;

    /// <summary>The held item kinds (<see cref="IsKind"/> with a count).</summary>
    public static int HeldKinds(IEnumerable<ItemStack> items) => items.Count(item => item.Quantity > 0 && IsKind(item.ItemId));

    public static SpoilsGrant Decide(QuestBattleRecord record, ReadOnlySpan<byte> body, CharacterEconomy economy)
    {
        ArgumentNullException.ThrowIfNull(record);
        return Decide(SpoilsReport.DrawnItems(record), SpoilsReport.DrawnCoins(record), body, economy);
    }

    public static SpoilsGrant Decide(IReadOnlyList<ushort> pieces, IReadOnlyList<ushort> coins, ReadOnlySpan<byte> body, CharacterEconomy economy)
    {
        ArgumentNullException.ThrowIfNull(pieces);
        ArgumentNullException.ThrowIfNull(coins);
        ArgumentNullException.ThrowIfNull(economy);
        if (body.Length != SettlementCodec.DecisionsBodyLength)
            throw new ArgumentException($"The body of C2S 035F is {SettlementCodec.DecisionsBodyLength} bytes.", nameof(body));
        var held = economy.Items.Where(item => item.Quantity > 0).ToDictionary(item => item.ItemId, item => item.Quantity);
        var notes = new List<string>();

        // The kinds discarded for room leave whole (only kinds the bag holds; a gem or Ore is no kind of it).
        var discarded = new HashSet<ushort>();
        for (var index = 0; index < DiscardedKinds; index++)
        {
            var kind = BinaryPrimitives.ReadUInt16BigEndian(body[(SettlementCodec.DiscardedKindsAt + 2 * index)..]);
            if (kind != 0 && IsKind(kind) && held.Remove(kind))
                discarded.Add(kind);
        }
        if (discarded.Count > 0)
            notes.Add($"discarded for room {string.Join(", ", discarded.Order())}");

        // One decision a kind: the bit of its first entry; the kinds in the order of their first entry.
        foreach (var kind in pieces.Distinct())
        {
            var first = IndexOf(pieces, kind);
            var count = pieces.Count(piece => piece == kind);
            if (!SettlementCodec.Acquires(body, first))
            {
                notes.Add($"{kind} x{count} discarded");
                continue;
            }
            var before = held.GetValueOrDefault(kind);
            var cap = IsGem(kind) ? GemMaximum : kind == ForgeRules.Ore ? OreMaximum : Stack;
            if (before == 0 && IsKind(kind) && HeldKinds(held.Select(pair => new ItemStack(pair.Key, pair.Value))) >= ItemKinds)
            {
                notes.Add($"{kind} x{count} not taken ({ItemKinds} kinds held)");
                continue;
            }
            var after = Math.Min(cap, before + count);
            if (after > before)
                held[kind] = after;
            notes.Add(after - before == count ? $"{kind} +{count}" : $"{kind} +{after - before} of {count} (the most is {cap})");
        }
        var given = coins.GroupBy(coin => coin).Select(group => new OldCoinStack(group.Key, group.Count())).ToArray();
        if (given.Length > 0)
            notes.Add("Old Coins " + string.Join(", ", given.Select(coin => $"{coin.CoinId} x{coin.Count}")));
        var items = held.Where(pair => pair.Value > 0).Select(pair => new ItemStack(pair.Key, pair.Value)).OrderBy(item => item.ItemId).ToArray();
        return new SpoilsGrant(given, items, notes.Count == 0 ? "nothing" : string.Join("; ", notes));
    }

    public static SpoilsGrant Decide(QuestBattleRecord record, ReadOnlySpan<byte> body, CharacterEconomy economy, Character character, byte status,
        Battle.ClientWeaponCatalog weapons)
    {
        ArgumentNullException.ThrowIfNull(character);
        ArgumentNullException.ThrowIfNull(weapons);
        var grant = Decide(record, body, economy);
        var drawn = SpoilsReport.DrawnWeaponCopies(record, status, weapons);
        var slots = SpoilsReport.ArmorySlotsOf(character, weapons);
        var removed = new List<int>();
        for (var slot = 0; slot < slots.Count; slot++)
            if (body[SpoilsReport.ArmoryDiscardAt + slot] == 1 && slots[slot].Id != character.EquippedWeaponInstanceId)
                removed.Add(slots[slot].Id);
        var capacity = ArmorySlots.Active ? ArmorySlots.Capacity : Battle.ClientWeaponCatalog.ArmoryStorageCapacity;
        var held = character.Weapons.Count - removed.Count;
        var added = new List<WeaponInstance>();
        var notes = new List<string>();
        for (var weapon = 0; weapon < drawn.Count; weapon++)
        {
            if (body[SpoilsReport.WeaponAcquireAt + weapon] != 1)
            {
                notes.Add($"weapon {drawn[weapon].Definition.CatalogId} left");
                continue;
            }
            if (held >= capacity)
            {
                notes.Add($"weapon {drawn[weapon].Definition.CatalogId} not taken (the Armory holds {capacity})");
                continue;
            }
            added.Add(drawn[weapon].Copy);
            held++;
            notes.Add($"weapon {drawn[weapon].Definition.CatalogId} acquired");
        }
        if (removed.Count > 0)
            notes.Insert(0, $"Armory discards {string.Join(", ", removed)}");
        return grant with
        {
            RemovedWeapons = removed.AsReadOnly(), AddedWeapons = added.AsReadOnly(),
            Text = notes.Count == 0 ? grant.Text : $"{string.Join("; ", notes)}; {grant.Text}",
        };
    }

    public static SpoilsGrant Decide(QuestBattleRecord record, ReadOnlySpan<byte> body, CharacterEconomy economy, Character character,
        CharacterProgress progress, Battle.ClientWeaponCatalog weapons, ClientGearCatalog gear)
    {
        ArgumentNullException.ThrowIfNull(progress);
        ArgumentNullException.ThrowIfNull(gear);
        var grant = Decide(record, body, economy, character, progress.Status, weapons);
        var (owned, text) = RetailWardrobe.Decide(RetailWardrobe.DrawnGear(record, character, progress.Status, gear), body, character, progress, gear);
        return text.Length == 0 && owned is null ? grant : grant with { OwnedGear = owned, Text = text.Length == 0 ? grant.Text : $"{text}; {grant.Text}" };
    }

    private static int IndexOf(IReadOnlyList<ushort> pieces, ushort kind)
    {
        for (var index = 0; index < pieces.Count; index++)
            if (pieces[index] == kind)
                return index;
        return -1;
    }
}
