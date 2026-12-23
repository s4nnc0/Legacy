namespace Legacy.Server.Game.Scenario;

/// <summary>An offer script of a quest.</summary>
public sealed record QuestOffer(int Selector, int Yes, int No, bool SaysAccepted, bool SendsToClerk, bool Direct);

/// <summary>A Continue / Abandon script and the value of each choice.</summary>
public sealed record QuestContinue(int Selector, int Continue, int Abandon);

/// <summary>One quest of the client.</summary>
public sealed record QuestDefinition(ushort Id, string Name, int Grade, int Giver, int Map, int Players, QuestOffer[] Offers,
    QuestContinue[] Continues, int[] HandIns, int Fail)
{
    /// <summary>The first offer script, or null.</summary>
    public QuestOffer? Offer => Offers.Length == 0 ? null : Offers[0];

    /// <summary>The first Continue / Abandon script, or null (574, 545, 546 and 573 have none: they cannot be abandoned).</summary>
    public QuestContinue? Continuation => Continues.Length == 0 ? null : Continues[0];

    /// <summary>A quest the giver offers through the Clerk (no command 48 in its first offer script).</summary>
    public bool ClerkQuest => Offer is { Direct: false };
}

/// <summary>
/// The quests of the client's LoadData (325 headers q·10000 + 199 of the native NPC script index, q 1..1000; 276 with an offer script, 49
/// without).
/// </summary>
public static partial class QuestCatalog
{
    /// <summary>The text table of the givers' names (command 25).</summary>
    public const int GiverTable = 32;

    /// <summary>The width of a text table in a handle.</summary>
    public const int TextTableWidth = 65534;

    /// <summary>The lookups over the generated table (a nested type: its initializer runs after the table's).</summary>
    private static class Index
    {
        public static readonly IReadOnlyDictionary<ushort, QuestDefinition> ById = Generated.ToDictionary(quest => quest.Id);

        public static readonly IReadOnlyDictionary<int, (QuestDefinition Quest, QuestOffer Offer)> Offers = Generated
            .SelectMany(quest => quest.Offers.Select(offer => (offer.Selector, Pair: (quest, offer)))).ToDictionary(item => item.Selector, item => item.Pair);

        public static readonly IReadOnlyDictionary<int, (QuestDefinition Quest, QuestContinue Continue)> Continues = Generated
            .SelectMany(quest => quest.Continues.Select(entry => (entry.Selector, Pair: (quest, entry)))).ToDictionary(item => item.Selector, item => item.Pair);
    }

    /// <summary>Every quest with a header, by id.</summary>
    public static IReadOnlyList<QuestDefinition> All => Generated;

    public static bool TryGet(ushort id, out QuestDefinition quest) => Index.ById.TryGetValue(id, out quest!);

    /// <summary>Whether <paramref name="id"/> may be sent where the client takes a quest id: 1..1000 with a header.</summary>
    public static bool IsSendable(int id) => id is > 0 and <= 1000 && Index.ById.ContainsKey((ushort)id);

    public static bool TryGetOffer(int selector, out QuestDefinition quest, out QuestOffer offer)
    {
        var found = Index.Offers.TryGetValue(selector, out var pair);
        (quest, offer) = found ? pair : (null!, null!);
        return found;
    }

    public static bool TryGetContinue(int selector, out QuestDefinition quest, out QuestContinue item)
    {
        var found = Index.Continues.TryGetValue(selector, out var pair);
        (quest, item) = found ? pair : (null!, null!);
        return found;
    }

    /// <summary>The giver's handle of text table 32 for its index there.</summary>
    public static int GiverHandle(int index) => GiverTable * TextTableWidth + index;
}
