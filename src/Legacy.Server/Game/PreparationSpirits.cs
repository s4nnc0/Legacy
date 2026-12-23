using Legacy.Server.Battle;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game;

/// <summary>
/// The Spirits a player holds in the task-6 list of Battle Preparations under item loans (<see cref="SpiritsTestingRule.Shelf"/>).
/// </summary>
public static class PreparationSpirits
{
    /// <summary>Whether <paramref name="id"/> is one of the 50 Spirits the client names.</summary>
    public static bool IsSpirit(ushort id) => id is >= 77 and <= 124 or 474 or 475;

    /// <summary>Whether the rule fills the free rows of a lent page.</summary>
    public static bool Fills => (ArenaMatch.SpiritsRule & SpiritsTestingRule.Shelf) != 0;

    /// <summary>The lent page of this member with the Spirits the character holds: one read of its items, nothing saved or spent.</summary>
    internal static IReadOnlyList<ItemStack> Fill(GameSessionContext session, ArenaRoomRegistry.Room room, IGameRepository? repository,
        IReadOnlyList<ItemStack> rows, ushort confirmed)
    {
        if (rows.Count >= ArenaWireCodec.PreparationItemSlots ||
            (repository as ICharacterEconomyRepository)?.GetEconomy(session.AccountId, session.CharacterId) is not { } economy)
            return rows;
        var filled = RowsWith(rows, economy.Items, confirmed);
        if (filled.Count > rows.Count)
            ConsoleLog.Info($"Game[{session.ConnectionId}] room 0x{room.Id:X8} Battle Preparations Spirits: {filled.Count - rows.Count} held in the free rows, " +
                $"{filled.Count}/{ArenaWireCodec.PreparationItemSlots} rows.");
        return filled;
    }

    internal static IReadOnlyList<ItemStack> RowsWith(IReadOnlyList<ItemStack> rows, IReadOnlyList<ItemStack> held, ushort confirmed)
    {
        var spirits = held
            .Where(item => item.Quantity > 0 && IsSpirit(item.ItemId) && !PreparationHiddenItems.Hides(item.ItemId) &&
                !rows.Any(row => row.ItemId == item.ItemId))
            .OrderBy(item => item.ItemId == confirmed ? 0 : 1).ThenBy(item => item.ItemId)
            .Take(Math.Max(0, ArenaWireCodec.PreparationItemSlots - rows.Count)).ToArray();
        if (spirits.Length == 0)
            return rows;
        var lead = spirits[0].ItemId == confirmed ? 1 : 0;
        var specials = rows.TakeWhile(row => CityItemCategories.Of(row.ItemId) != CityItemCategories.Support).Count();
        return [.. spirits.Take(lead), .. rows.Take(specials), .. spirits.Skip(lead), .. rows.Skip(specials)];
    }
}
