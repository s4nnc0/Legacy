using System.Collections.Concurrent;
using System.Reflection;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle.Split;

/// <summary>The pending Results under <c>campaignResults: boundToReturn</c>.</summary>
internal static class PveResultsSweep
{
    public static readonly TimeSpan Life = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan Period = TimeSpan.FromSeconds(1);

    /// <summary>The lines of one sweep, at most; the rest are counted in one more line.</summary>
    public const int LinesPerSweep = 8;

    private const BindingFlags Statics = BindingFlags.NonPublic | BindingFlags.Static;

    private static readonly ConcurrentDictionary<int, CampaignBattleResult>? CampaignPending =
        typeof(CampaignBattleResults).GetField("Pending", Statics)?.GetValue(null) as ConcurrentDictionary<int, CampaignBattleResult>;

    private static readonly ConcurrentDictionary<int, ArenaBattleResult>? ArenaPending =
        typeof(ArenaBattleResults).GetField("Pending", Statics)?.GetValue(null) as ConcurrentDictionary<int, ArenaBattleResult>;

    /// <summary>Leaf lock of the two tables of first sightings: nothing inside it writes a line or waits.</summary>
    private static readonly object Gate = new();
    private static readonly Dictionary<int, (CampaignBattleResult Result, long Seen)> CampaignSeen = [];
    private static readonly Dictionary<int, (ArenaBattleResult Result, long Seen)> ArenaSeen = [];
    private static readonly object StartGate = new();
    private static readonly FaultLineBudget Faults = new(1, TimeSpan.FromSeconds(10));
    private static Thread? _thread;
    private static ManualResetEventSlim? _stop;
    private static long _ended, _expired;

    /// <summary>The tables not found by their names, or null when both are.</summary>
    public static string? Missing =>
        CampaignPending is null && ArenaPending is null ? "CampaignBattleResults.Pending, ArenaBattleResults.Pending"
        : CampaignPending is null ? "CampaignBattleResults.Pending"
        : ArenaPending is null ? "ArenaBattleResults.Pending"
        : null;

    internal static Func<int, bool>? OnlyHook { get; set; }

    /// <summary>Pending results ended by a newer one of the other kind.</summary>
    public static long Ended => Interlocked.Read(ref _ended);

    /// <summary>Pending results ended by their age.</summary>
    public static long Expired => Interlocked.Read(ref _expired);

    public static bool Running
    {
        get { lock (StartGate) return _thread is not null; }
    }

    /// <summary>Starts the thread once (a second call changes nothing).</summary>
    public static void Start()
    {
        if (Missing is { } missing)
        {
            ConsoleLog.Warning($"Campaign results: {missing} not found by name; pending Results are not swept (boundToReturn " +
                "ends a stale Arena result only at a Campaign arming from the Battle process).");
            return;
        }
        lock (StartGate)
        {
            if (_thread is not null)
                return;
            var stop = new ManualResetEventSlim(false);
            var thread = new Thread(() => Run(stop)) { IsBackground = true, Name = "campaign results" };
            _stop = stop;
            _thread = thread;
            thread.Start();
        }
    }

    /// <summary>Ends the thread (none running: nothing) and forgets the sightings.</summary>
    public static void Stop()
    {
        Thread? thread;
        ManualResetEventSlim? stop;
        lock (StartGate)
        {
            thread = _thread;
            stop = _stop;
            _thread = null;
            _stop = null;
        }
        if (thread is null)
            return;
        stop!.Set();
        thread.Join(TimeSpan.FromSeconds(2));
        lock (Gate)
        {
            CampaignSeen.Clear();
            ArenaSeen.Clear();
        }
    }

    private static void Run(ManualResetEventSlim stop)
    {
        while (!stop.Wait(Period))
        {
            try
            {
                foreach (var line in SweepOnce(Environment.TickCount64))
                    ConsoleLog.Warning(line);
            }
            catch (Exception exception)
            {
                if (Faults.Admit($"Campaign results: a sweep failed ({exception.GetType().Name}: {exception.Message}); the next one " +
                        "runs in a second.") is { } line)
                    ConsoleLog.Warning(line);
            }
        }
    }

    /// <summary>
    /// One look at both tables at <paramref name="now"/> (Environment.TickCount64); the lines to write (outside every lock).
    /// </summary>
    internal static IReadOnlyList<string> SweepOnce(long now)
    {
        if (CampaignPending is not { } campaign || ArenaPending is not { } arena)
            return [];
        var lines = new List<string>();
        var more = 0;
        void Line(string text)
        {
            if (lines.Count < LinesPerSweep)
                lines.Add(text);
            else
                more++;
        }
        var lifeMs = (long)Life.TotalMilliseconds;
        lock (Gate)
        {
            Track(campaign, CampaignSeen, now);
            Track(arena, ArenaSeen, now);
            foreach (var (character, held) in CampaignSeen.ToArray())
            {
                if (!ArenaSeen.TryGetValue(character, out var other) || held.Seen == other.Seen)
                    continue;
                if (held.Seen < other.Seen)
                {
                    if (!((ICollection<KeyValuePair<int, CampaignBattleResult>>)campaign).Remove(new(character, held.Result)))
                        continue;
                    CampaignSeen.Remove(character);
                    Interlocked.Increment(ref _ended);
                    Line($"Campaign results: the pending Campaign Results of character {character} ended: the Arena/Confront battle " +
                        $"of match {other.Result.MatchId} ended after it and holds the Results return now (campaignResults boundToReturn).");
                }
                else
                {
                    if (!((ICollection<KeyValuePair<int, ArenaBattleResult>>)arena).Remove(new(character, other.Result)))
                        continue;
                    ArenaSeen.Remove(character);
                    Interlocked.Increment(ref _ended);
                    Line($"Campaign results: the pending Results of match {other.Result.MatchId} for character {character} ended: a " +
                        "Campaign battle ended after it and holds the Results return now (campaignResults boundToReturn).");
                }
            }
            foreach (var (character, held) in CampaignSeen.ToArray())
            {
                if (now - held.Seen < lifeMs ||
                    !((ICollection<KeyValuePair<int, CampaignBattleResult>>)campaign).Remove(new(character, held.Result)))
                    continue;
                CampaignSeen.Remove(character);
                Interlocked.Increment(ref _expired);
                Line($"Campaign results: the pending Campaign Results of character {character} were dropped {Life.TotalMinutes:0} min after " +
                    "they were armed; no Results login came.");
            }
            foreach (var (character, held) in ArenaSeen.ToArray())
            {
                if (now - held.Seen < lifeMs ||
                    !((ICollection<KeyValuePair<int, ArenaBattleResult>>)arena).Remove(new(character, held.Result)))
                    continue;
                ArenaSeen.Remove(character);
                Interlocked.Increment(ref _expired);
                Line($"Campaign results: the pending Results of match {held.Result.MatchId} for character {character} were dropped " +
                    $"{Life.TotalMinutes:0} min after they were armed; no Results login came.");
            }
        }
        if (more > 0)
            lines.Add($"Campaign results: {more} more pending Results ended in this sweep.");
        return lines;
    }

    /// <summary>Notes every pending result not seen before (or replaced) at <paramref name="now"/>; forgets the ones taken.</summary>
    private static void Track<T>(ConcurrentDictionary<int, T> pending, Dictionary<int, (T Result, long Seen)> seen, long now)
        where T : class
    {
        var only = OnlyHook;
        foreach (var (character, result) in pending)
            if ((only is null || only(character)) && (!seen.TryGetValue(character, out var known) || !ReferenceEquals(known.Result, result)))
                seen[character] = (result, now);
        foreach (var (character, known) in seen.ToArray())
            if (!pending.TryGetValue(character, out var result) || !ReferenceEquals(result, known.Result))
                seen.Remove(character);
    }
}
