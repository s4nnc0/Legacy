using Legacy.Server.Battle;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;

namespace Legacy.Server.Game;

public static class PreparationItemLoans
{
    public const int PageCount = 9;
    public const int LaterPageSize = 55;

    private static readonly ushort[] BaseItems =
    [
        .. Enumerable.Range(6, 24).Select(id => (ushort)id), 32, 33, 36, 37, .. Enumerable.Range(42, 12).Select(id => (ushort)id),
        .. Enumerable.Range(57, 20).Select(id => (ushort)id), 289, 290, 744, 745, 746, 747,
    ];

    private const ushort GuildGem = 173;

    private static volatile ItemLoanTestingRule _rule = ItemLoanTestingRule.Off;

    /// <summary>The special items the client names (category 0, ids 6..936 without the unnamed rows).</summary>
    public static IReadOnlyList<ushort> Specials { get; }

    /// <summary>The support items (category 1, ids above the gems 1..5).</summary>
    public static IReadOnlyList<ushort> Supports { get; }

    private static readonly ushort[][] Pages;
    private static readonly bool[] Lendable;

    static PreparationItemLoans()
    {
        var specials = new List<ushort>();
        var supports = new List<ushort>();
        for (var id = 6; id < CityItemCategories.Count; id++)
        {
            var category = CityItemCategories.Of((ushort)id);
            if (category == CityItemCategories.Special && !IsUnnamed(id))
                specials.Add((ushort)id);
            else if (category == CityItemCategories.Support)
                supports.Add((ushort)id);
        }
        Specials = specials;
        Supports = supports;
        var later = specials.Where(id => BattleItemElements.IsSpiritOrSoul(id))
            .Concat(specials.Where(id => id == GuildGem))
            .Concat(specials.Where(id => !BaseItems.Contains(id) && !BattleItemElements.IsSpiritOrSoul(id) && id != GuildGem))
            .ToArray();
        Pages = [BaseItems.Where(specials.Contains).ToArray(), .. later.Chunk(LaterPageSize)];
        Lendable = new bool[CityItemCategories.Count];
        foreach (var id in specials.Concat(supports))
            Lendable[id] = true;
    }

    private static bool IsUnnamed(int id) => id is >= 476 and <= 521 or >= 524 and <= 569;

    public static ItemLoanTestingRule Rule => _rule;

    public static void Use(ItemLoanTestingRule rule) => _rule = rule;

    public static IReadOnlyList<ushort> PageOf(int page) => Pages[page];

    public static string Describe() => _rule == ItemLoanTestingRule.Off
        ? "Item loans: Off (Battle Preparations lists the items each character holds)."
        : _rule == ItemLoanTestingRule.Base
        ? $"Item loans: Base (the same list at every opening: the {Pages[0].Length} base special items and all {Supports.Count} support items; nothing is saved or spent)."
        : $"Item loans: {_rule} ({Specials.Count} special items in {Pages.Length} pages of {Pages[0].Length}/{LaterPageSize}, a page per " +
          $"opening, and all {Supports.Count} support items on every page; nothing is saved or spent).";

    /// <summary>Whether the rule lends <paramref name="id"/>.</summary>
    public static bool Lends(ushort id) => _rule switch
    {
        _ when PreparationHiddenItems.Hides(id) => false,
        ItemLoanTestingRule.All => id < Lendable.Length && Lendable[id],
        ItemLoanTestingRule.Base => Pages[0].Contains(id) || Supports.Contains(id),
        _ => false,
    };

    /// <summary>The next page of lent items for this member (task 6), or false when the rule is off.</summary>
    public static bool TryPage(GameSessionContext session, ArenaRoomRegistry.Room room, ArenaRoomRegistry.Member member, int sequence,
        out byte[] packet, Persistence.IGameRepository? repository = null)
    {
        packet = [];
        if (_rule == ItemLoanTestingRule.Off)
            return false;
        var page = _rule == ItemLoanTestingRule.Base ? 0 : (int)(((uint)Interlocked.Increment(ref member.ItemPageNext) - 1u) % PageCount);
        var rows = RowsOf(page, member.Pick?.SpecialItemId ?? 0);
        if (PreparationSpirits.Fills) rows = PreparationSpirits.Fill(session, room, repository, rows, member.Pick?.SpecialItemId ?? 0);
        packet = CityMainCommands.BuildShelf(sequence, ArenaWireCodec.PreparationItemsTask, ArenaWireCodec.PreparationItemSlots, rows);
        ConsoleLog.Info($"Game[{session.ConnectionId}] room 0x{room.Id:X8} Battle Preparations items lent: page {page + 1}/" +
            $"{(_rule == ItemLoanTestingRule.Base ? 1 : PageCount)}, " +
            $"{rows.Count - Supports.Count} special ({Pages[page][0]}..{Pages[page][^1]}) and {Supports.Count} support items.");
        return true;
    }

    /// <summary>The rows of one page: the seat's confirmed special item when the page lacks it, the page, every support item.</summary>
    public static IReadOnlyList<ItemStack> RowsOf(int page, ushort confirmed)
    {
        var rows = new List<ItemStack>(ArenaWireCodec.PreparationItemSlots);
        if (confirmed != 0 && Lends(confirmed) && !Pages[page].Contains(confirmed))
            rows.Add(new ItemStack(confirmed, 1));
        rows.AddRange(Pages[page].Select(id => new ItemStack(id, 1)));
        rows.AddRange(Supports.Select(id => new ItemStack(id, 1)));
        if (PreparationHiddenItems.Active) rows.RemoveAll(row => PreparationHiddenItems.Hides(row.ItemId));
        return rows;
    }
}
