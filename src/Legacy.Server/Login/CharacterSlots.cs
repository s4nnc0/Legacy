using Legacy.Server.Configuration;

namespace Legacy.Server.Login;

/// <summary>
/// <see cref="CharacterSlotsTestingRule"/>: the characters an account may hold, and which of the five slot records of the 01:01 reply the
/// client draws.
/// </summary>
public static class CharacterSlots
{
    /// <summary>The id of a hidden slot.</summary>
    public const int HiddenSlotId = 0;

    private static CharacterSlotsTestingRule _rule = CharacterSlotsTestingRule.Five;

    public static CharacterSlotsTestingRule Rule => _rule;

    /// <summary>The first test of the hooks: false under five.</summary>
    public static bool Limited => _rule != CharacterSlotsTestingRule.Five;

    /// <summary>The characters an account may hold (the member's value: 2 or 5).</summary>
    public static int Limit => (int)_rule;

    public static void Use(CharacterSlotsTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.characterSlots must be two or five; the configuration gives {rule:D}.");
        _rule = rule;
    }

    public static bool Hides(int slot, int held) => Limited && slot >= Math.Max(held, Limit);

    /// <summary>Whether an account holding <paramref name="held"/> characters may create one more.</summary>
    public static bool HasRoom(int held) => held < Limit;

    /// <summary>The line of a 03:01 the rule refuses (one per refused creation).</summary>
    public static string RefusalLine(long connectionId, int accountId, int held) =>
        $"Login[{connectionId}] character creation refused by testing.characterSlots {_rule}: the account {accountId} holds {held} " +
        $"character{(held == 1 ? "" : "s")}, {Limit} at most; 03:01 answers -1 and nothing is stored.";

    /// <summary>The start line's text.</summary>
    public static string StartLine() =>
        $"Character slots: {_rule} (" + (Limited
            ? $"an account holds {Limit} characters at most; 01:01 keeps its five slot records and its length, and a slot past the larger " +
              $"of {Limit} and the account's characters carries id 0, which the character list draws no row for: a new account " +
              $"sees {Limit} empty slots, an account that holds more keeps every character it has; 03:01 is refused (-1) while the account " +
              $"holds {Limit} or more, and the storage is asked with a limit of {Limit}; 02:07 is unchanged"
            : "an account holds five characters at most and every 01:01 shows five slots") + ").";
}
