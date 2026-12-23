using System.Text;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    private static BattleLogTestingRule _battleLogRule = BattleLogTestingRule.Legacy;

    /// <summary>The rule of every match created afterwards (set once at start).</summary>
    public static void UseBattleLogRule(BattleLogTestingRule rule) => _battleLogRule = rule;

    public static BattleLogTestingRule BattleLogRule => _battleLogRule;

    public const int LieutenantNpcLineLimit = 150;
    public const int PhaseLieutenantOnNpc = 0, PhaseNpcOnPlayer = 1, PhasePlayerOnNpc = 2;
    private const int PhaseKinds = 3;
    private const int PhaseSeconds = 10;

    private static readonly string[] PhaseNames = ["lieutenant on NPC", "NPC on player", "player on NPC"];

    private readonly BattleLogTestingRule _battleLog = _battleLogRule;
    private readonly int[] _hitPhase = new int[PhaseKinds * PhaseSeconds];
    private bool _hitPhaseNoted;

    private bool BattleLogSplit => _battleLog == BattleLogTestingRule.Split;

    /// <summary>The NPC field's lines (troop returns, captains down).</summary>
    private void FieldLog(string message)
    {
        if (BattleLogSplit)
            AuthorityLine($"{message}.");
        else
            AuthorityLine($"Arena match {Id}: {message}.");
    }

    /// <summary>Under split the whole lieutenant hit line is decided here (true); false leaves it to the legacy cap.</summary>
    private bool LieutenantLineSplit(string line)
    {
        if (!BattleLogSplit)
            return false;
        var always = line.Contains("defeated", StringComparison.Ordinal) || line.Contains(" hit p", StringComparison.Ordinal) ||
            line.Contains(" hit by p", StringComparison.Ordinal);
        if (always || _ltHitLines++ < LieutenantNpcLineLimit)
            AuthorityLine($"{line}.");
        return true;
    }

    /// <summary>A lieutenant line written (legacy) or after the lock with the match prefix once (split).</summary>
    private void LieutenantLog(string message)
    {
        if (!BattleLogSplit)
        {
            ConsoleLog.Info(message);
            return;
        }
        var prefix = $"Arena match {Id}: ";
        AuthorityLine(message.StartsWith(prefix, StringComparison.Ordinal) ? message[prefix.Length..] : message);
    }

    /// <summary>The prefix a line of <see cref="AuthorityLine"/> carries in its own text: once under split.</summary>
    private string LegacyPrefix => BattleLogSplit ? "" : $"Arena match {Id}: ";

    /// <summary>The time a timed line shows: the server clock as it is (legacy, UTC) or local (split).</summary>
    private DateTimeOffset LogTime(DateTimeOffset now) => BattleLogSplit ? now.ToLocalTime() : now;

    /// <summary>An accepted hit of one kind at the battle clock's whole second modulo 10.</summary>
    private void NotePhase(int kind, DateTimeOffset now)
    {
        if (!BattleLogSplit || _startedAt is not { } started || kind is < 0 or >= PhaseKinds)
            return;
        var second = (int)((now - started).Ticks / TimeSpan.TicksPerSecond % PhaseSeconds);
        if (second < 0)
            second += PhaseSeconds;
        _hitPhase[kind * PhaseSeconds + second]++;
        _hitPhaseNoted = true;
    }

    /// <summary>Every 30 s with the event counts: the phase line of the window, then a new window.</summary>
    private void LogHitPhases()
    {
        if (!BattleLogSplit || !_hitPhaseNoted)
            return;
        var line = new StringBuilder("hit phase 30s (whole seconds of the battle clock mod 10, 0..9):");
        for (var kind = 0; kind < PhaseKinds; kind++)
        {
            line.Append(kind == 0 ? " " : "; ").Append(PhaseNames[kind]).Append(" [");
            for (var second = 0; second < PhaseSeconds; second++)
                line.Append(second == 0 ? "" : " ").Append(_hitPhase[kind * PhaseSeconds + second]);
            line.Append(']');
        }
        AuthorityLine(line.Append('.').ToString());
        Array.Clear(_hitPhase);
        _hitPhaseNoted = false;
    }
}
