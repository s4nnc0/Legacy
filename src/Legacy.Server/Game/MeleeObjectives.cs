using Legacy.Server.Battle;
using Legacy.Server.Configuration;

namespace Legacy.Server.Game;

public static class MeleeObjectives
{
    /// <summary>Suppress Enemy (wire 112 = 0): every enemy base.</summary>
    public const byte SuppressEnemy = 0;

    /// <summary>"2,000 K.O.s" (wire 112 = 2).</summary>
    public const byte Defeat2000 = 2;

    /// <summary>Suppress All (wire 112 = 3): every base, the neutral ones too.</summary>
    public const byte SuppressAll = 3;

    /// <summary>"3,000 K.O.s" (wire 112 = 4).</summary>
    public const byte Defeat3000 = 4;

    /// <summary>Judgment K.O.s (wire 116 = 0): the teams' K.O. sums at the time limit.</summary>
    public const byte JudgmentKnockouts = 0;

    /// <summary>Judgment Overall Rating (wire 116 = 1).</summary>
    public const byte JudgmentOverall = 1;

    /// <summary>Judgment None (wire 116 = 3): a draw at the time limit.</summary>
    public const byte JudgmentNone = 3;

    /// <summary>Quick Melee categories: 0 Capture, 1 Defeat, 2 Confront, 3 Search, 4 Destroy, 5 All.</summary>
    public const byte QuickCapture = 0, QuickDefeat = 1;

    private static MeleeModesTestingRule _rule = MeleeModesTestingRule.None;

    /// <summary>The rule of every room created and every match launched afterwards (set once at start, in both roles).</summary>
    public static MeleeModesTestingRule Rule => _rule;

    public static bool Active => _rule != MeleeModesTestingRule.None;

    private const MeleeModesTestingRule Defined = MeleeModesTestingRule.Capture | MeleeModesTestingRule.Destroy |
        MeleeModesTestingRule.Defeat | MeleeModesTestingRule.Search | MeleeModesTestingRule.Unknown | MeleeModesTestingRule.Leader;

    private const MeleeModesTestingRule Built = MeleeModesTestingRule.Capture | MeleeModesTestingRule.Defeat;

    public static void Use(MeleeModesTestingRule rule)
    {
        if ((rule & ~Defined) != 0)
            throw new ArgumentOutOfRangeException(nameof(rule), rule,
                "testing.meleeModes must be none or a combination of capture, destroy, defeat, search, unknown and leader.");
        _rule = rule;
    }

    public static string StartLine(MeleeModesTestingRule rule)
    {
        if (rule == MeleeModesTestingRule.None)
            return "Melee modes: none (every Melee and Mock room is a Confront).";
        var kept = new List<string>();
        if (rule.HasFlag(MeleeModesTestingRule.Capture))
            kept.Add("Suppress Enemy and Suppress All (Quick Melee Capture; the battle ends when the capturing team holds every enemy base, or every base)");
        if (rule.HasFlag(MeleeModesTestingRule.Defeat))
            kept.Add("Defeat 2,000 and 3,000 enemies (Quick Melee Defeat creates 2,000; the battle ends at the team's K.O.s)");
        var unbuilt = Enum.GetValues<MeleeModesTestingRule>()
            .Where(flag => flag != MeleeModesTestingRule.None && (Built & flag) == 0 && rule.HasFlag(flag))
            .Select(flag => flag.ToString().ToLowerInvariant()).ToArray();
        return $"Melee modes: {rule} (Melee and Mock rooms keep " + (kept.Count == 0 ? "no objective" : string.Join("; ", kept)) +
            ", with the room's Judgment K.O.s, Commander K.O.s or None, Overall Rating taken as K.O.s; never an end on ten commander " +
            "K.O.s; every other objective is a Confront" +
            (unbuilt.Length == 0 ? "" : $"; {string.Join(", ", unbuilt)}: not built, played as Confront") + ").";
    }

    /// <summary>Whether the rule keeps this objective (wire 112).</summary>
    public static bool Keeps(byte objective) => objective switch
    {
        SuppressEnemy or SuppressAll => _rule.HasFlag(MeleeModesTestingRule.Capture),
        Defeat2000 or Defeat3000 => _rule.HasFlag(MeleeModesTestingRule.Defeat),
        _ => false,
    };

    /// <summary>
    /// Whether a room of this mode (wire 6) keeps the objective of its request: modes 0 and 1 only, and only an objective the rule keeps.
    /// </summary>
    public static bool Keeps(byte roomMode, byte objective) =>
        roomMode is 0 or 1 && Keeps(objective);

    /// <summary>The room's Judgment for a kept objective: K.O.s, Commander K.O.s and None as the creator chose.</summary>
    public static byte JudgmentFor(byte judgment) =>
        judgment is JudgmentKnockouts or ArenaWireCodec.JudgmentCommanderKnockouts or JudgmentNone ? judgment : JudgmentKnockouts;

    /// <summary>
    /// The room configuration's objective and Judgment (wire 112 / 116) from the creator's request when the rule keeps the request's
    /// objective.
    /// </summary>
    public static bool ApplyRoomRules(ReadOnlySpan<byte> request, byte[] configuration, byte mode)
    {
        if (_rule == MeleeModesTestingRule.None || !Keeps(mode, request[ArenaWireCodec.VictoryConditionOffset]))
            return false;
        configuration[ArenaWireCodec.VictoryConditionOffset] = request[ArenaWireCodec.VictoryConditionOffset];
        configuration[ArenaWireCodec.JudgmentOffset] = JudgmentFor(request[ArenaWireCodec.JudgmentOffset]);
        return true;
    }

    /// <summary>The objective a Quick Melee create of this category makes, or null (a Confront).</summary>
    public static byte? QuickObjective(byte category) => category switch
    {
        QuickCapture when _rule.HasFlag(MeleeModesTestingRule.Capture) => SuppressEnemy,
        QuickDefeat when _rule.HasFlag(MeleeModesTestingRule.Defeat) => Defeat2000,
        _ => null,
    };

    /// <summary>A Quick Melee create request with the category's objective and Judgment K.O.s (the Fan Castle room's).</summary>
    public static byte[] QuickRequest(byte[] request, byte category)
    {
        if (QuickObjective(category) is not { } objective)
            return request;
        var copy = request.ToArray();
        copy[ArenaWireCodec.VictoryConditionOffset] = objective;
        copy[ArenaWireCodec.JudgmentOffset] = JudgmentKnockouts;
        return copy;
    }

    /// <summary>The Quick Melee category of a room's objective: 0/3 Capture, 2/4 Defeat, 5 Confront; others none.</summary>
    public static byte? CategoryOf(byte objective) => objective switch
    {
        SuppressEnemy or SuppressAll => QuickCapture,
        Defeat2000 or Defeat3000 => QuickDefeat,
        ArenaWireCodec.ConfrontVariant => QuickMeleeWireCodec.Confront,
        _ => null,
    };

    /// <summary>
    /// The battle's rules with the room's objective and Judgment when the rule keeps the room's objective; the same rules otherwise (a
    /// Confront, every byte).
    /// </summary>
    public static ArenaRules LaunchRules(int roomId, byte[] roomConfiguration, ArenaRules rules)
    {
        ArgumentNullException.ThrowIfNull(roomConfiguration);
        ArgumentNullException.ThrowIfNull(rules);
        if (_rule == MeleeModesTestingRule.None || roomConfiguration.Length <= ArenaWireCodec.JudgmentOffset)
            return rules;
        var objective = roomConfiguration[ArenaWireCodec.VictoryConditionOffset];
        if (!Keeps(roomConfiguration[ArenaWireCodec.ModeOffset], objective))
            return rules;
        var judgment = JudgmentFor(roomConfiguration[ArenaWireCodec.JudgmentOffset]);
        Diagnostics.ConsoleLog.Info($"Melee modes: room 0x{roomId:X8} launches {NameOf(objective)} (bootstrap wire 33 = {objective}), " +
            $"Judgment {JudgmentName(judgment)} (wire 39 = {judgment}).");
        return rules with { Objective = objective, Judgment = judgment };
    }

    /// <summary>The objective's name in the log.</summary>
    public static string NameOf(byte objective) => objective switch
    {
        SuppressEnemy => "Suppress Enemy",
        Defeat2000 => "2,000 K.O.s",
        SuppressAll => "Suppress All",
        Defeat3000 => "3,000 K.O.s",
        ArenaWireCodec.ConfrontVariant => "Confront",
        _ => $"objective {objective}",
    };

    /// <summary>The Judgment's name in the log.</summary>
    public static string JudgmentName(byte judgment) => judgment switch
    {
        JudgmentKnockouts => "K.O.s",
        JudgmentOverall => "Overall Rating",
        ArenaWireCodec.JudgmentCommanderKnockouts => "Commander K.O.s",
        JudgmentNone => "None",
        _ => $"Judgment {judgment}",
    };
}
