using System.Globalization;
using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaNpcField
{
    private static GarrisonLogTestingRule _garrisonLogRule = GarrisonLogTestingRule.Lines;

    /// <summary>The rule of every field created afterwards (set once at start); a value outside the enum is refused.</summary>
    public static void UseGarrisonLogRule(GarrisonLogTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new ArgumentOutOfRangeException(nameof(rule), rule, "testing.garrisonLog must be lines or summary.");
        _garrisonLogRule = rule;
    }

    public static GarrisonLogTestingRule GarrisonLogRule => _garrisonLogRule;

    /// <summary>The summary lines of one field.</summary>
    public const int GarrisonSummaryLimit = 200;

    private readonly GarrisonLogTestingRule _garrisonLog = _garrisonLogRule;
    private GarrisonStay[] _stays = [];
    private int _summaryLines;

    private bool GarrisonSummary => _garrisonLog == GarrisonLogTestingRule.Summary;

    /// <summary>A player's stay at a base: where, since when, the owner then, the groups asked and when they came.</summary>
    private sealed class GarrisonStay
    {
        public int Base { get; set; } = -1;
        public DateTimeOffset Since { get; set; }
        public byte Owner { get; set; }
        public HashSet<Group> Asked { get; } = [];
        public DateTimeOffset? First { get; set; }
        public DateTimeOffset? Last { get; set; }
        public bool Closed { get; set; }
    }

    /// <summary>The start line of the rule.</summary>
    public static string GarrisonLogStartLine(GarrisonLogTestingRule rule, NpcStreamingTestingRule streaming) =>
        $"Garrison log: {rule} (" + (rule == GarrisonLogTestingRule.Summary
            ? "one line closes each stay of a player at a base: garrison whole when every group of its garrison that waited has come, " +
              "with the seconds to the first and the last event 29; garrison left or garrison taken when the player went away (or no " +
              "player has a place) or the base changed owner first, garrison open when the match ended first, each with the groups " +
              "still waiting; garrison none when nothing of it waited (standing, down); " +
              $"at most {GarrisonSummaryLimit} a match; no garrison: lines"
            : $"a garrison: line each step a garrison waits, at most {GarrisonLineLimit} a match") +
        (rule != GarrisonLogTestingRule.Lines && streaming == NpcStreamingTestingRule.Radius ? "; no effect: npcStreaming is radius" : "") + ").";

    /// <summary>Under summary, each step for each player.</summary>
    private void NoteGarrison(int player, int players, int standing, List<Group> waiting, DateTimeOffset now)
    {
        // No garrison: lines under summary: their counter stands at its limit before the step's check.
        _garrisonLines = GarrisonLineLimit;
        if (player == 0 && _stays.Length > players)
        {
            for (var gone = players; gone < _stays.Length; gone++)
                if (_stays[gone].Base >= 0 && !_stays[gone].Closed)
                    CloseStay(gone, _stays[gone], now, "left");
            Array.Resize(ref _stays, players);
        }
        if (_stays.Length < players)
        {
            var from = _stays.Length;
            Array.Resize(ref _stays, players);
            for (var index = from; index < players; index++)
                _stays[index] = new GarrisonStay();
        }
        var stay = _stays[player];
        if (stay.Base >= 0 && (stay.Base != standing || _bases[stay.Base].Owner != stay.Owner))
        {
            if (!stay.Closed)
                CloseStay(player, stay, now, _bases[stay.Base].Owner != stay.Owner ? "taken" : "left");
            stay.Base = -1;
        }
        if (standing < 0)
            return;
        var arrived = stay.Base < 0;
        if (arrived || stay.Closed && waiting.Count > 0)
        {
            stay.Base = standing;
            stay.Since = now;
            stay.Owner = _bases[standing].Owner;
            stay.Asked.Clear();
            stay.First = null;
            stay.Last = null;
            stay.Closed = false;
            if (arrived && waiting.Count == 0)
            {
                var garrison = _bases[standing].Garrison;
                SummaryLine(
                    $"garrison none: player {player} base {standing} (kind {_bases[standing].Definition.Kind}), nothing to ask: " +
                    $"{garrison.Count} group(s), {garrison.Count(group => group.Active)} standing, " +
                    $"{garrison.Count(group => !group.Active && (group.Defeated || group.LeaderDown))} down");
                stay.Closed = true;
                return;
            }
        }
        if (stay.Closed)
            return;
        stay.Asked.UnionWith(waiting);
        NoteCame(stay);
        if (waiting.Count > 0)
            return;
        SummaryLine(
            $"garrison whole: player {player} base {stay.Base} (kind {_bases[stay.Base].Definition.Kind}) after " +
            $"{Seconds((stay.Last ?? now) - stay.Since)} s, {stay.Asked.Count} group(s) asked, " +
            (stay.First is { } first ? $"the first came after {Seconds(first - stay.Since)} s" : "none came"));
        stay.Closed = true;
    }

    /// <summary>The last event 29 of each asked group since the stay's start: the first and the last of them.</summary>
    private void NoteCame(GarrisonStay stay)
    {
        foreach (var group in stay.Asked)
        {
            if (group.Source.ObjectId >= _activatedAt.Length)
                continue;
            var at = _activatedAt[group.Source.ObjectId];
            if (at < stay.Since)
                continue;
            if (stay.First is null || at < stay.First)
                stay.First = at;
            if (stay.Last is null || at > stay.Last)
                stay.Last = at;
        }
    }

    internal bool GarrisonStaysOpen => GarrisonSummary && Array.Exists(_stays, stay => stay.Base >= 0 && !stay.Closed);

    /// <summary>Under summary the end of every stay, in the order of the players.</summary>
    internal void EndGarrisonStays(DateTimeOffset now, string reason)
    {
        if (!GarrisonSummary)
            return;
        for (var index = 0; index < _stays.Length; index++)
            if (_stays[index].Base >= 0 && !_stays[index].Closed)
                CloseStay(index, _stays[index], now, reason);
        _stays = [];
    }

    /// <summary>
    /// A stay that ends before its garrison was whole: the groups asked, those that came (an event 29 since the stay's start), and those
    /// still waiting.
    /// </summary>
    private void CloseStay(int player, GarrisonStay stay, DateTimeOffset now, string reason)
    {
        NoteCame(stay);
        var came = stay.Asked.Count(group => CameDuring(stay, group));
        var still = stay.Asked.Count(group => !CameDuring(stay, group) && !group.Defeated);
        SummaryLine(
            $"garrison {reason}: player {player} base {stay.Base} (kind {_bases[stay.Base].Definition.Kind}) after " +
            $"{Seconds(now - stay.Since)} s{(reason == "taken" ? $", owner now {_bases[stay.Base].Owner}" : "")}, " +
            $"{stay.Asked.Count} group(s) asked, {came} came" +
            (stay.First is { } first ? $" (the first after {Seconds(first - stay.Since)} s)" : "") + $", {still} still waiting");
        stay.Closed = true;
    }

    /// <summary>The group's last event 29 is from the stay, its first step included.</summary>
    private bool CameDuring(GarrisonStay stay, Group group) =>
        group.Source.ObjectId < _activatedAt.Length && _activatedAt[group.Source.ObjectId] >= stay.Since;

    private static string Seconds(TimeSpan span) => span.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture);

    private void SummaryLine(string line)
    {
        if (_summaryLines++ < GarrisonSummaryLimit)
            Log?.Invoke(line);
    }
}
