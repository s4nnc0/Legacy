using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Game;
using Legacy.Server.Persistence;

namespace Legacy.Server.Login;

/// <summary>
/// <see cref="SameNameTestingRule"/>: the same name for characters of different origins (the hometown of the creation screen).
/// </summary>
public static class SameName
{
    /// <summary>03:01: the name is taken on that origin.</summary>
    public const int Taken = -10308;

    /// <summary>03:04 and 03:01: the storage does not take the name itself.</summary>
    public const int NameRefused = -10310;

    /// <summary>03:01: the origin is none of the creation screen's.</summary>
    public const int OriginRefused = -40410;

    private static volatile SameNameTestingRule _rule = SameNameTestingRule.Off;

    /// <summary>The rule of every request afterwards (testing.sameName, set once at start in both roles).</summary>
    public static SameNameTestingRule Rule => _rule;

    /// <summary>The rule's own switch.</summary>
    public static bool On => _rule != SameNameTestingRule.Off;

    /// <summary>The first test of the hooks: the rule is on and the client shows each character's origin after its name.</summary>
    public static bool Retail => On && OriginSuffix.Active;

    /// <summary>Whether a server of these options serves the rule (the commands that run beside a server read the options alone).</summary>
    public static bool RetailUnder(TestingOptions testing)
    {
        ArgumentNullException.ThrowIfNull(testing);
        return testing.SameName != SameNameTestingRule.Off && testing.OriginSuffix == OriginSuffixTestingRule.Origin;
    }

    /// <summary>Sets the rule; a value outside the enum is refused and the rule stays.</summary>
    public static void Use(SameNameTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.sameName must be off or retail; the configuration gives {rule:D}.");
        _rule = rule;
    }

    /// <summary>The start line of testing.sameName.</summary>
    public static string StartLine() => _rule == SameNameTestingRule.Off
        ? "Same name: Off (a character name is unique in the whole storage; 03:04 answers -10308 for a taken name)."
        : Retail
            ? "Same name: Retail (a name is unique for each origin 1..59: 03:04 answers [u16 N][N x u32] the origins taken, -10310 for a " +
              "name the storage does not take; 03:01 refuses the same name and origin with -10308 and an origin outside 1..59 with -40410; " +
              "tell, block, kick and points-grant take \"name.suffix\" and refuse a bare name several characters have)."
            : "Same name: Retail (not served: it needs testing.originSuffix origin, or two characters of one name would look the same; " +
              "every request is answered as under off).";

    /// <summary>Whether the Login requests of <paramref name="repository"/> follow the rule (a storage of characters by name).</summary>
    public static bool Serves(IGameRepository repository) => Retail && NameOrigins.Supports(repository);

    /// <summary>The answer of 03:04: the origins the name is taken on, or -10310 for a name the storage does not take.</summary>
    public static byte[] NameCheck(IGameRepository repository, LoginSessionContext session, int sequence, string name)
    {
        ArgumentNullException.ThrowIfNull(session);
        var holders = NameOrigins.Holders(repository, name);
        var taken = holders is null ? [] : TakenOrigins(holders);
        ConsoleLog.Info(
            $"Login[{session.ConnectionId}] character-name check " +
            $"(Name: {name}, {(holders is null ? "refused" : $"Origins taken: {(taken.Length == 0 ? "none" : string.Join(' ', taken))}")}).");
        return holders is null
            ? LoginWireCodec.BuildNameCheckResult(sequence, NameRefused)
            : LoginWireCodec.BuildNameCheckOrigins(sequence, taken);
    }

    /// <summary>
    /// The origins 1..59 the client shows the characters with (<see cref="NameOrigin.Of(int, int)"/>), each once, ascending.
    /// </summary>
    public static int[] TakenOrigins(IEnumerable<NameHolder> holders) =>
        [.. holders.Select(holder => NameOrigin.Of(holder.Origin, holder.ServerId))
            .Where(NameOrigin.IsCreatable).Distinct().Order()];

    /// <summary>What 03:01 refuses <paramref name="appearance"/> with before a slot is looked at, or 0.</summary>
    public static int Refusal(IGameRepository repository, CharacterAppearance appearance)
    {
        ArgumentNullException.ThrowIfNull(appearance);
        if (!NameOrigin.IsCreatable(appearance.Origin))
            return OriginRefused;
        if (NameOrigins.Holders(repository, appearance.Name) is not { } holders)
            return NameRefused;
        return holders.Any(holder => NameOrigin.Of(holder.Origin, holder.ServerId) == appearance.Origin) ? Taken : 0;
    }

    /// <summary>
    /// The character of 03:01 on its name and origin, while the account holds fewer than <see cref="CharacterSlots"/> allows.
    /// </summary>
    public static Character? Create(IGameRepository repository, int accountId, CharacterAppearance appearance, ref int refusal)
    {
        var created = NameOrigins.Create(repository, accountId, appearance,
            CharacterSlots.Limited ? CharacterSlots.Limit : LoginWireCodec.CharacterSlotCount);
        if (created is null)
            refusal = Refusal(repository, appearance);
        return created;
    }
}
