using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    private static EmptyMatchTestingRule _emptyMatchRule = EmptyMatchTestingRule.End;

    /// <summary>The rule of every match started afterwards (set once at start).</summary>
    public static void UseEmptyMatchRule(EmptyMatchTestingRule rule) => _emptyMatchRule = rule;

    public static EmptyMatchTestingRule EmptyMatchRule => _emptyMatchRule;

    private readonly EmptyMatchTestingRule _emptyMatch = _emptyMatchRule;

    /// <summary>Whether the COMs keep the battle going: a player is connected, or the rule keeps an empty battle.</summary>
    private bool KeepsComs => _emptyMatch == EmptyMatchTestingRule.Continue || Participants.Any(item => !_gone[item.Index]);
}
