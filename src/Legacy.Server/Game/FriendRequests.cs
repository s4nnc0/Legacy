using Legacy.Server.Diagnostics;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game;

/// <summary>The friend requests waiting for an answer, in memory only (a restart forgets them).</summary>
internal static class FriendRequests
{
    /// <summary>How long a request waits for the target's answer.</summary>
    public static readonly TimeSpan Deadline = TimeSpan.FromSeconds(60);

    /// <summary>How often the deadlines are looked at.</summary>
    public static readonly TimeSpan Tick = TimeSpan.FromSeconds(1);

    /// <summary>
    /// One side of a request: its connection, its character, its body in the scene, and its name and origin as the lines carry them.
    /// </summary>
    internal sealed record Side(long Connection, FriendKey Key, int Body, byte[] Name, ushort Origin);

    internal sealed record Request(Side Asker, Side Target, long DeadlineAt);

    /// <summary>Why a request may not be opened (none, or the client's code for it).</summary>
    internal enum Refusal
    {
        None,
        AskerBusy,
        TargetReplying,
        TargetAsking,
    }

    private static readonly object Gate = new();
    private static readonly Dictionary<long, Request> ByAsker = [];
    private static readonly Dictionary<long, Request> ByTarget = [];
    private static Timer? _timer;

    /// <summary>The clock of the deadlines in milliseconds.</summary>
    internal static Func<long> Clock { get; set; } = static () => Environment.TickCount64;

    internal static Action? EnteredProbe { get; set; }

    internal static object Lock => Gate;

    /// <summary>The requests a connection is part of, as asker or as target (each counts against the limit of its character).</summary>
    public static int Pending(long connection)
    {
        lock (Gate)
        {
            EnteredProbe?.Invoke();
            return (ByAsker.ContainsKey(connection) ? 1 : 0) + (ByTarget.ContainsKey(connection) ? 1 : 0);
        }
    }

    /// <summary>
    /// Whether an open request (6901 sent; no 0405, 0406, 0407, end of a connection or deadline yet) has this connection as its target.
    /// </summary>
    public static bool IsAsked(long connection)
    {
        lock (Gate)
        {
            EnteredProbe?.Invoke();
            return ByTarget.ContainsKey(connection);
        }
    }

    public static bool IsAsking(long asker, long target)
    {
        lock (Gate)
        {
            EnteredProbe?.Invoke();
            return ByAsker.TryGetValue(asker, out var request) && request.Target.Connection == target;
        }
    }

    public static Refusal Check(long asker, long target)
    {
        lock (Gate)
        {
            EnteredProbe?.Invoke();
            return RefusalLocked(asker, target);
        }
    }

    /// <summary>Opens the request unless a refusal holds; the deadline is <see cref="Deadline"/> from now.</summary>
    public static Refusal TryOpen(Side asker, Side target, out Request request)
    {
        ArgumentNullException.ThrowIfNull(asker);
        ArgumentNullException.ThrowIfNull(target);
        request = new Request(asker, target, Clock() + (long)Deadline.TotalMilliseconds);
        Refusal refusal;
        lock (Gate)
        {
            EnteredProbe?.Invoke();
            refusal = RefusalLocked(asker.Connection, target.Connection);
            if (refusal == Refusal.None)
            {
                ByAsker[asker.Connection] = request;
                ByTarget[target.Connection] = request;
            }
        }
        if (refusal == Refusal.None)
            StartTimer();
        return refusal;
    }

    private static Refusal RefusalLocked(long asker, long target)
    {
        if (ByAsker.ContainsKey(asker))
            return Refusal.AskerBusy;
        if (ByTarget.ContainsKey(target))
            return Refusal.TargetReplying;
        if (ByAsker.ContainsKey(target))
            return Refusal.TargetAsking;
        return Refusal.None;
    }

    public static Request? TakeForReply(long target, int askerBody)
    {
        lock (Gate)
        {
            EnteredProbe?.Invoke();
            if (!ByTarget.TryGetValue(target, out var request) || request.Asker.Body != askerBody)
                return null;
            RemoveLocked(request);
            return request;
        }
    }

    public static Request? TakeForRetraction(long asker, int targetBody)
    {
        lock (Gate)
        {
            EnteredProbe?.Invoke();
            if (!ByAsker.TryGetValue(asker, out var request) || request.Target.Body != targetBody)
                return null;
            RemoveLocked(request);
            return request;
        }
    }

    /// <summary>The connection ended: the request it asked and the request it was asked, both taken out.</summary>
    public static (Request? Asked, Request? Targeted) Closed(long connection)
    {
        lock (Gate)
        {
            EnteredProbe?.Invoke();
            ByAsker.TryGetValue(connection, out var asked);
            ByTarget.TryGetValue(connection, out var targeted);
            if (asked is not null)
                RemoveLocked(asked);
            if (targeted is not null)
                RemoveLocked(targeted);
            return (asked, targeted);
        }
    }

    public static IReadOnlyList<Request> Between(int a, int b)
    {
        List<Request>? between = null;
        lock (Gate)
        {
            EnteredProbe?.Invoke();
            foreach (var request in ByAsker.Values)
                if (request.Asker.Key.CharacterId == a && request.Target.Key.CharacterId == b ||
                    request.Asker.Key.CharacterId == b && request.Target.Key.CharacterId == a)
                    (between ??= []).Add(request);
            if (between is not null)
                foreach (var request in between)
                    RemoveLocked(request);
        }
        return between is null ? [] : between;
    }

    /// <summary>
    /// The requests past their deadline, taken out under the lock; outside it <see cref="Friends"/> closes both sides of each.
    /// </summary>
    public static IReadOnlyList<Request> Sweep()
    {
        var now = Clock();
        List<Request>? expired = null;
        lock (Gate)
        {
            EnteredProbe?.Invoke();
            foreach (var request in ByAsker.Values)
                if (request.DeadlineAt <= now)
                    (expired ??= []).Add(request);
            if (expired is not null)
                foreach (var request in expired)
                    RemoveLocked(request);
        }
        if (expired is null)
            return [];
        Friends.CloseExpired(expired);
        return expired;
    }

    private static void RemoveLocked(Request request)
    {
        if (ByAsker.TryGetValue(request.Asker.Connection, out var asked) && ReferenceEquals(asked, request))
            ByAsker.Remove(request.Asker.Connection);
        if (ByTarget.TryGetValue(request.Target.Connection, out var targeted) && ReferenceEquals(targeted, request))
            ByTarget.Remove(request.Target.Connection);
    }

    /// <summary>The one timer of the map, made at the first request (none exists while no request was ever opened).</summary>
    private static void StartTimer()
    {
        if (Volatile.Read(ref _timer) is not null)
            return;
        var timer = new Timer(static _ => Tock(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        if (Interlocked.CompareExchange(ref _timer, timer, null) is not null)
        {
            timer.Dispose();
            return;
        }
        timer.Change(Tick, Tick);
    }

    private static void Tock()
    {
        try
        {
            Sweep();
        }
        catch (Exception exception)
        {
            ConsoleLog.Warning($"friends: the request deadlines failed ({exception.GetType().Name}: {exception.Message}).");
        }
    }

    /// <summary>The requests open.</summary>
    internal static int Count
    {
        get
        {
            lock (Gate) return ByAsker.Count;
        }
    }

    /// <summary>Hook: forgets every request.</summary>
    internal static void Reset()
    {
        lock (Gate)
        {
            ByAsker.Clear();
            ByTarget.Clear();
        }
    }
}
