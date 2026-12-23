using System.Diagnostics;
using System.Text;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Login;

public static class PasswordPolicy
{
    /// <summary>What makes a password weak, in the order the rules are checked; None is a password the policy takes.</summary>
    public enum Weakness
    {
        None,
        Control,
        Short,
        FewDistinct,
        Run,
        HasName,
        Common,
    }

    /// <summary>The fewest different characters (case ignored) of a new password.</summary>
    public const int MinDistinct = 5;

    /// <summary>The lowest and the highest <see cref="PasswordPolicyOptions.MinLength"/>.</summary>
    public const int LowestMinLength = 8, HighestMinLength = 13;

    /// <summary>The highest <see cref="PasswordPolicyOptions.FailedLoginsPerDay"/>.</summary>
    public const int HighestFailedLoginsPerDay = 100_000;

    /// <summary>The highest <see cref="PasswordPolicyOptions.RejectFloorMs"/>.</summary>
    public const int HighestRejectFloorMs = 10_000;

    /// <summary>An account name shorter than this is not looked for inside the password.</summary>
    public const int NameInsideFrom = 3;

    /// <summary>At most one refusal line in this period; the others are counted on the next one.</summary>
    public static readonly TimeSpan LinePeriod = TimeSpan.FromSeconds(1);

    /// <summary>
    /// The common passwords whose letters, with the digits, signs and spaces before the first letter and after the last taken off, a new
    /// password may not be (case ignored).
    /// </summary>
    internal static readonly IReadOnlySet<string> CommonStems = new HashSet<string>(StringComparer.Ordinal)
    {
        "password", "passw0rd", "p@ssword", "pass", "passwort", "qwerty", "qwertz", "azerty", "qwer", "qwertyuiop",
        "asdf", "asdfgh", "asdfghjkl", "zxcv", "zxcvbn", "zxcvbnm", "iloveyou", "letmein", "welcome", "monkey", "dragon",
        "master", "admin", "administrator", "root", "login", "abc", "abcd", "test", "testing", "guest", "user",
        "football", "baseball", "soccer", "sunshine", "princess", "shadow", "superman", "batman", "starwars", "trustno",
        "secret", "changeme", "default", "hello", "freedom", "whatever", "legacy",
        "caocao", "guanyu", "zhaoyun", "liubei", "sunquan", "lubu",
    };

    /// <summary>Whole passwords (case ignored) of keys pressed in turn across two rows, and the like.</summary>
    internal static readonly IReadOnlySet<string> CommonWhole = new HashSet<string>(StringComparer.Ordinal)
    {
        "1q2w3e4r", "1q2w3e4r5t", "1q2w3e4r5t6y", "1q2w3e4r5t6y7u", "q1w2e3r4t5", "q1w2e3r4t5y6", "1qaz2wsx", "1qaz2wsx3edc",
        "1qaz2wsx3edc4rfv", "zaq12wsx", "zaq1xsw2", "a1b2c3d4e5", "a1b2c3d4e5f6", "1a2b3c4d5e", "qazwsxedc", "qazwsxedcrfv",
        "1234qwer", "qwer1234", "1234abcd", "abcd1234", "q1w2e3r4", "aa123456", "123qweasd", "qweasdzxc", "1qazxsw2",
    };

    private static readonly object LineGate = new();
    private static volatile PasswordPolicyTestingRule _rule = PasswordPolicyTestingRule.Off;
    private static volatile PasswordPolicyOptions _values = new();
    private static long _lastLine = long.MinValue / 2;
    private static long _hidden;
    private static long _refusedNewAccounts;

    public static PasswordPolicyTestingRule Rule => _rule;

    /// <summary>The numbers in force (the defaults until <see cref="Use"/> sets Enforce).</summary>
    public static PasswordPolicyOptions Values => _values;

    /// <summary>The first test of the server's hooks: false under Off.</summary>
    public static bool Active => _rule == PasswordPolicyTestingRule.Enforce;

    internal static Func<long> Clock { get; set; } = static () => (long)Stopwatch.GetElapsedTime(0).TotalMilliseconds;

    /// <summary>The rule and numbers from now on; refused like the configuration would be refused.</summary>
    public static void Use(PasswordPolicyTestingRule rule, PasswordPolicyOptions? values = null)
    {
        values = Validate(rule, values);
        _values = values;
        _rule = rule;
    }

    public static PasswordPolicyOptions Validate(PasswordPolicyTestingRule rule, PasswordPolicyOptions? values)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.passwordPolicy must be off or enforce; the configuration gives {rule:D}.");
        values ??= new PasswordPolicyOptions();
        if (rule == PasswordPolicyTestingRule.Enforce &&
            (values.MinLength is < LowestMinLength or > HighestMinLength ||
             values.FailedLoginsPerDay is < 0 or > HighestFailedLoginsPerDay || values.RejectFloorMs is < 0 or > HighestRejectFloorMs))
            throw new InvalidDataException($"testing.passwordPolicyValues needs minLength from {LowestMinLength} to {HighestMinLength}, " +
                $"failedLoginsPerDay from 0 to {HighestFailedLoginsPerDay} and rejectFloorMs from 0 to {HighestRejectFloorMs}; the " +
                $"configuration gives {values.MinLength}, {values.FailedLoginsPerDay} and {values.RejectFloorMs}.");
        return values;
    }

    /// <summary>The start line of the rule and the numbers in force.</summary>
    public static string StartLine()
    {
        var rule = _rule;
        var values = _values;
        if (rule == PasswordPolicyTestingRule.Off)
            return "Password policy: Off (an account is created and a password set with any password that is not empty; an account " +
                "name has no daily limit on refused account logins).";
        return $"Password policy: Enforce (account-create, account-password and a test period's first-login account refuse a password " +
            $"with a control character or a byte-order mark, shorter than {values.MinLength} characters, with fewer than {MinDistinct} " +
            "different characters, one run of consecutive characters, the account name in it, or a common password; " +
            (values.FailedLoginsPerDay == 0
                ? "no daily limit on refused account logins"
                : $"an account name takes {values.FailedLoginsPerDay} refused account logins 01:01 a day over every address, an address " +
                  $"it logged in from before aside; one with none left is answered {LoginStoragePolicy.NotResponding} without the storage " +
                  $"read and the password check, {values.RejectFloorMs} ms after it came at the earliest, its connection open") + ").";
    }

    public static Weakness Check(string? name, string password, PasswordPolicyOptions values)
    {
        ArgumentNullException.ThrowIfNull(password);
        ArgumentNullException.ThrowIfNull(values);
        name ??= "";
        foreach (var character in password)
            if (char.IsControl(character) || character == '\uFEFF')
                return Weakness.Control;
        var runes = Lower(password);
        if (runes.Count < values.MinLength)
            return Weakness.Short;
        if (runes.Distinct().Count() < MinDistinct)
            return Weakness.FewDistinct;
        if (IsRun(runes))
            return Weakness.Run;
        if (name.Length >= NameInsideFrom && password.Contains(name, StringComparison.OrdinalIgnoreCase))
            return Weakness.HasName;
        var lower = password.ToLowerInvariant();
        if (CommonWhole.Contains(lower) || CommonStems.Contains(Stem(lower)))
            return Weakness.Common;
        return Weakness.None;
    }

    /// <summary>What a refused password breaks, for the administrator's message; never the password.</summary>
    public static string Describe(Weakness weakness, PasswordPolicyOptions values) => weakness switch
    {
        Weakness.Control => "holds a control character or a byte-order mark",
        Weakness.Short => $"is shorter than {values.MinLength} characters",
        Weakness.FewDistinct => $"has fewer than {MinDistinct} different characters",
        Weakness.Run => "is one run of consecutive characters",
        Weakness.HasName => "holds the account name",
        Weakness.Common => "is a common password",
        _ => "is taken",
    };

    /// <summary><c>account-create</c> and <c>account-password</c>, with the command's own configuration.</summary>
    public static void RequireForCommand(TestingOptions testing, string name, string password)
    {
        ArgumentNullException.ThrowIfNull(testing);
        if (testing.PasswordPolicy == PasswordPolicyTestingRule.Off)
            return;
        var values = Validate(testing.PasswordPolicy, testing.PasswordPolicyValues);
        var weakness = Check(name, password ?? "", values);
        if (weakness != Weakness.None)
            throw new ArgumentException($"The password is refused: it {Describe(weakness, values)} (testing.passwordPolicy enforce); " +
                "nothing is stored.");
    }

    /// <summary>A test period's first-login account (<c>Game.TestPeriodAccounts</c>), under Enforce.</summary>
    public static bool RefusesNewAccount(string password, string name)
    {
        var values = _values;
        var weakness = Check(name, password ?? "", values);
        if (weakness == Weakness.None)
            return false;
        var refused = Interlocked.Increment(ref _refusedNewAccounts);
        var now = Clock();
        long hidden;
        lock (LineGate)
        {
            if (now - _lastLine < (long)LinePeriod.TotalMilliseconds)
            {
                _hidden++;
                return true;
            }
            _lastLine = now;
            hidden = _hidden;
            _hidden = 0;
        }
        // Neither the name nor the password goes into the line: they are the login's credentials.
        LastChance.GuardedLine(error: false, $"Test period: a refused login made no account: its password {Describe(weakness, values)} " +
            $"(passwordPolicy; {refused} since the start" + (hidden > 0 ? $"; {hidden} more since the last line" : "") + ").");
        return true;
    }

    /// <summary>The code points of <paramref name="text"/> in lower case (invariant).</summary>
    private static List<int> Lower(string text)
    {
        var runes = new List<int>(text.Length);
        foreach (var rune in text.EnumerateRunes())
            runes.Add(Rune.ToLowerInvariant(rune).Value);
        return runes;
    }

    /// <summary>Every step from one character to the next is +1, or every one is -1 (abcdef, 9876543210).</summary>
    private static bool IsRun(List<int> runes)
    {
        if (runes.Count < 2)
            return false;
        var step = runes[1] - runes[0];
        if (step is not (1 or -1))
            return false;
        for (var index = 2; index < runes.Count; index++)
            if (runes[index] - runes[index - 1] != step)
                return false;
        return true;
    }

    /// <summary>The password without the digits, signs and spaces before its first letter and after its last.</summary>
    private static string Stem(string lower)
    {
        var first = 0;
        var last = lower.Length - 1;
        while (first <= last && !char.IsLetter(lower[first]))
            first++;
        while (last >= first && !char.IsLetter(lower[last]))
            last--;
        return first > last ? "" : lower[first..(last + 1)];
    }
}
