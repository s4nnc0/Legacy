namespace Legacy.Server.Game;

/// <summary>
/// <c>testing.hiddenItems</c>: special and support item ids that no list the server builds from its own stock shows to anybody and that
/// Battle Preparations lends to nobody.
/// </summary>
public static class PreparationHiddenItems
{
    /// <summary>The ids the client's item table has (one flag per id) and the same ids, lowest first, each once.</summary>
    private sealed class State(bool[] hidden, ushort[] ids)
    {
        public bool[] Hidden { get; } = hidden;

        public ushort[] Ids { get; } = ids;
    }

    /// <summary>
    /// The lists outside Battle Preparations that the server builds from item ids of its own and this rule does not filter.
    /// </summary>
    private static readonly (string List, Func<ushort, bool> Names)[] OtherLists =
    [
        ("the Merchant's stock (task 113)", id => CityMarketCatalog.Merchant.Any(offer => offer.ItemId == id)),
        ("the Antiques Dealer's stock (task 123)", id => CityAntiquesCatalog.Items.Any(offer => offer.ItemId == id)),
        ("the Musou board's bonus rows", id => CityCourtyardWireCodec.FirstBoard.Any(row => row.ItemId == id)),
        ("the Forge's orbs", id => ForgeRules.Orbs.Contains(id)),
        ("the Loom's scrolls", id => LoomRules.Scrolls.Contains(id)),
    ];

    private static volatile State? _state;

    /// <summary>Whether any item is hidden.</summary>
    public static bool Active => _state is not null;

    /// <summary>The hidden ids, lowest first, each once; empty when none is hidden.</summary>
    public static IReadOnlyList<ushort> Ids => _state?.Ids ?? [];

    /// <summary>Sets the hidden ids (<c>testing.hiddenItems</c>, set once at start); null or empty hides nothing.</summary>
    public static void Use(IReadOnlyList<ushort>? ids)
    {
        if (ids is null || ids.Count == 0)
        {
            _state = null;
            return;
        }
        var hidden = new bool[CityItemCategories.Count];
        foreach (var id in ids)
        {
            if (!PreparationItemLoans.Specials.Contains(id) && !PreparationItemLoans.Supports.Contains(id))
                throw new InvalidDataException(
                    $"testing.hiddenItems: {id} is not a special or support item the client names (special items 6..936 of " +
                    "category 0 without the unnamed 476..521 and 524..569, support items of category 1 above the gems 1..5).");
            var lists = OtherLists.Where(list => list.Names(id)).Select(list => list.List).ToArray();
            if (lists.Length > 0)
                throw new InvalidDataException(
                    $"testing.hiddenItems: {id} is in {string.Join(", ", lists)}, a list this rule does not filter.");
            hidden[id] = true;
        }
        var sorted = new List<ushort>(ids.Count);
        for (var id = 0; id < hidden.Length; id++)
            if (hidden[id])
                sorted.Add((ushort)id);
        _state = new State(hidden, [.. sorted]);
    }

    /// <summary>Whether <paramref name="id"/> is hidden.</summary>
    public static bool Hides(ushort id) => _state is { } state && id < state.Hidden.Length && state.Hidden[id];

    /// <summary>The start line of the rule (written only when an item is hidden).</summary>
    public static string StartLine()
    {
        if (_state is not { } state)
            return "Hidden items: none (every Battle Preparations item list unchanged).";
        var specials = state.Ids.Where(id => PreparationItemLoans.Specials.Contains(id)).ToArray();
        var supports = state.Ids.Where(id => !PreparationItemLoans.Specials.Contains(id)).ToArray();
        static string Named(ushort[] ids) => ids.Length == 0 ? "none" : string.Join(", ", ids);
        return $"Hidden items: {state.Ids.Length} (special {Named(specials)}; support {Named(supports)}): Battle Preparations " +
            "leaves them out of every item list it sends (the lent pages of itemLoans, the seat's confirmed item at the head " +
            "of a page, the held items under itemLoans off, a Campaign room's held items) and lends none of them; an 080C " +
            "that names one is refused (-1) and a launch replaces one with none. None of them is in a list the server " +
            "builds from its own stock (the Merchant's and the Antiques Dealer's stock, the Musou board, the Forge's orbs " +
            "and the Loom's scrolls, checked at start). Owned copies, the storage and the client's item data are unchanged.";
    }
}
