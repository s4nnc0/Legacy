using System.Collections.Concurrent;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Transport;

/// <summary>The port a pre-authentication deadline and cap count by.</summary>
public enum PreAuthService
{
    /// <summary>
    /// The Login port: the account screen, the server list and the character screen run on it until the Game login retires it.
    /// </summary>
    Login,

    /// <summary>The Game port: unauthenticated until a valid login ticket (00:01) gives the session its character.</summary>
    Game,

    /// <summary>The Battle port: unauthenticated until a battle admission (the probe 00:01).</summary>
    Battle,
}

/// <summary>
/// The unauthenticated phase of a connection: an absolute deadline to reach the next phase, and a cap on how many connections of one port
/// may be unauthenticated at once.
/// </summary>
public static class PreAuthDeadline
{
    /// <summary>The seconds a login whose admission is in memory gets from its packet (<see cref="Admitting"/>).</summary>
    public const int AdmittingSeconds = 60;

    private static volatile PreAuthDeadlineTestingRule _rule = PreAuthDeadlineTestingRule.Off;
    private static volatile PreAuthCapTestingRule _capRule = PreAuthCapTestingRule.Off;
    private static volatile PreAuthDeadlineOptions _values = new();
    private static volatile PreAuthCapOptions _capValues = new();
    private static readonly PreAuthRegistry LoginPlaces = new("Login");
    private static readonly PreAuthRegistry GamePlaces = new("Game");
    private static readonly PreAuthRegistry BattlePlaces = new("Battle");

    public static PreAuthDeadlineTestingRule Rule => _rule;

    public static PreAuthCapTestingRule CapRule => _capRule;

    /// <summary>The seconds in force (the defaults until <see cref="Use"/> sets On).</summary>
    public static PreAuthDeadlineOptions Values => _values;

    /// <summary>The cap in force (the defaults until <see cref="UseCap"/> sets On).</summary>
    public static PreAuthCapOptions CapValues => _capValues;

    /// <summary>The first test of the hooks: false when both rules are off.</summary>
    public static bool Active => _rule == PreAuthDeadlineTestingRule.On || _capRule == PreAuthCapTestingRule.On;

    internal static PreAuthRegistry RegistryOf(PreAuthService service) => service switch
    {
        PreAuthService.Login => LoginPlaces,
        PreAuthService.Game => GamePlaces,
        _ => BattlePlaces,
    };

    internal static void UseClock(Func<long>? clock)
    {
        LoginPlaces.UseClock(clock);
        GamePlaces.UseClock(clock);
        BattlePlaces.UseClock(clock);
    }

    /// <summary>
    /// The deadline rule and its seconds of every connection afterwards; a number outside the enum, and under On a second below 1 or above
    /// a day, refuses the start.
    /// </summary>
    public static void Use(PreAuthDeadlineTestingRule rule, PreAuthDeadlineOptions? values = null)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.preAuthDeadline must be off or on; the configuration gives {rule:D}.");
        values ??= new PreAuthDeadlineOptions();
        if (rule == PreAuthDeadlineTestingRule.On)
        {
            Bound(values.KeyExchangeSeconds, "keyExchangeSeconds");
            Bound(values.LoginAccountSeconds, "loginAccountSeconds");
            Bound(values.GameLoginSeconds, "gameLoginSeconds");
            Bound(values.BattleAdmissionSeconds, "battleAdmissionSeconds");
        }
        _values = values;
        _rule = rule;
    }

    /// <summary>
    /// The cap rule and its number of every connection afterwards; a number outside the enum, and under On a cap below 1, refuses the
    /// start.
    /// </summary>
    public static void UseCap(PreAuthCapTestingRule rule, PreAuthCapOptions? values = null)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.preAuthCap must be off or on; the configuration gives {rule:D}.");
        values ??= new PreAuthCapOptions();
        if (rule == PreAuthCapTestingRule.On && values.PerPort < 1)
            throw new InvalidDataException($"testing.preAuthCapValues needs perPort of 1 or more; the configuration gives {values.PerPort}.");
        _capValues = values;
        _capRule = rule;
    }

    private static void Bound(int seconds, string name)
    {
        if (seconds is < 1 or > 86_400)
            throw new InvalidDataException($"testing.preAuthDeadlineValues.{name} must be between 1 and 86400 seconds; the configuration gives {seconds}.");
    }

    /// <summary>The start line of testing.preAuthDeadline.</summary>
    public static string StartLine()
    {
        var rule = _rule;
        var values = _values;
        return $"Pre-auth deadline: {rule} (" + (rule == PreAuthDeadlineTestingRule.On
            ? $"the key exchange within {values.KeyExchangeSeconds} s of the accept, then a Game login within {values.GameLoginSeconds} s, " +
              $"a Battle admission within {values.BattleAdmissionSeconds} s, and the Login screens " + (LoginScreensOpen
                ? "as long as testing.loginLink idle keeps them"
                : $"up to {values.LoginAccountSeconds} s") + "; " +
              "a packet before the authentication does not extend it (only a login whose admission is in memory gets " +
              $"{AdmittingSeconds} s from its packet); once authenticated the service's own lifetime stands"
            : "no pre-auth deadline: a connection keeps its service's own lifetime") + ").";
    }

    /// <summary>The start line of testing.preAuthCap.</summary>
    public static string CapStartLine()
    {
        var rule = _capRule;
        var values = _capValues;
        return $"Pre-auth cap: {rule} (" + (rule == PreAuthCapTestingRule.On
            ? $"at most {values.PerPort} unauthenticated connections at once on each port; one over it is closed before it " +
              "authenticates, the ones already open and every authenticated connection untouched"
            : "no separate cap: an unauthenticated connection holds a place under the port's own limit only") + ").";
    }

    /// <summary>Before the first read of a connection's loop.</summary>
    public static IDisposable? Connect(PreAuthService service, long id, CancellationTokenSource connection)
    {
        if (!Active)
            return null;
        var registry = RegistryOf(service);
        var deadline = _rule == PreAuthDeadlineTestingRule.On
            ? registry.Now() + (long)_values.KeyExchangeSeconds * 1000
            : long.MaxValue;
        var cap = _capRule == PreAuthCapTestingRule.On ? _capValues.PerPort : int.MaxValue;
        var place = registry.TryEnter(id, connection, deadline, cap, out var refused);
        if (!refused)
            return place;
        registry.LineRefused(id, cap);
        try
        {
            connection.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
        return null;
    }

    /// <summary>When the cipher is established: the deadline moves to this port's window after the key exchange.</summary>
    public static void KeyExchanged(PreAuthService service, long id, CancellationTokenSource connection)
    {
        if (!Active)
            return;
        var registry = RegistryOf(service);
        var deadline = _rule == PreAuthDeadlineTestingRule.On && !(service == PreAuthService.Login && LoginScreensOpen)
            ? registry.Now() + (long)WindowSeconds(service) * 1000
            : long.MaxValue;
        registry.Advance(connection, deadline);
    }

    /// <summary>
    /// Before a login whose admission is in memory runs its handler (the Game port, <c>GameProtocolProcessor.MayAdmit</c>).
    /// </summary>
    public static void Admitting(PreAuthService service, CancellationTokenSource connection)
    {
        if (_rule != PreAuthDeadlineTestingRule.On)
            return;
        var registry = RegistryOf(service);
        registry.Extend(connection, registry.Now() + (long)AdmittingSeconds * 1000);
    }

    /// <summary>
    /// When the login is accepted: the connection leaves the pre-auth set, so no deadline cuts it and it frees a cap place.
    /// </summary>
    public static void Authenticated(PreAuthService service, long id, CancellationTokenSource connection)
    {
        if (!Active)
            return;
        RegistryOf(service).Remove(connection);
    }

    /// <summary>testing.loginLink idle: the Login screens have no total limit, only that rule's silent window.</summary>
    private static bool LoginScreensOpen => LoginLink.Rule == LoginLinkTestingRule.Idle;

    /// <summary>The seconds after the key exchange of each port.</summary>
    internal static int WindowSeconds(PreAuthService service) => service switch
    {
        PreAuthService.Login => _values.LoginAccountSeconds,
        PreAuthService.Game => _values.GameLoginSeconds,
        _ => _values.BattleAdmissionSeconds,
    };
}

/// <summary>The unauthenticated connections of one port, keyed by the connection's own cancellation source.</summary>
internal sealed class PreAuthRegistry
{
    public const int Capacity = 32_768;

    public static readonly TimeSpan SweepPeriod = TimeSpan.FromSeconds(1);

    /// <summary>At most one line of each kind in this period; the others are counted on the next line.</summary>
    public static readonly TimeSpan LinePeriod = TimeSpan.FromSeconds(1);

    internal sealed class Place(PreAuthRegistry owner, long id, CancellationTokenSource connection, long deadline) : IDisposable
    {
        public readonly long Id = id;
        public readonly CancellationTokenSource Connection = connection;
        public long Deadline = deadline;

        public void Dispose() => owner.Forget(this);
    }

    private static readonly Func<long> SystemClock = static () => Environment.TickCount64;

    private readonly string _service;
    private readonly ConcurrentDictionary<CancellationTokenSource, Place> _places = new();
    private readonly object _timerGate = new();
    private readonly LineGate _closeLines = new(LinePeriod);
    private readonly LineGate _refuseLines = new(LinePeriod);
    private Func<long> _clock = SystemClock;
    private volatile bool _held;
    private int _count;
    private long _closed;
    private long _refused;
    private long _untracked;
    private Timer? _sweeper;

    public PreAuthRegistry(string service) => _service = service;

    /// <summary>Unauthenticated connections tracked now.</summary>
    public int Count => Volatile.Read(ref _count);

    /// <summary>Connections closed for passing their deadline since the start.</summary>
    public long Closed => Interlocked.Read(ref _closed);

    /// <summary>Connections refused for the cap since the start.</summary>
    public long Refused => Interlocked.Read(ref _refused);

    /// <summary>Connections let through untracked because the registry held <see cref="Capacity"/> places.</summary>
    public long Untracked => Interlocked.Read(ref _untracked);

    public long Now() => Volatile.Read(ref _clock)();

    internal void UseClock(Func<long>? clock) => Volatile.Write(ref _clock, clock ?? SystemClock);

    internal bool IsTracked(CancellationTokenSource connection) => _places.ContainsKey(connection);

    internal long DeadlineOf(long id)
    {
        foreach (var place in _places.Values)
            if (place.Id == id)
                return Volatile.Read(ref place.Deadline);
        return -1;
    }

    /// <summary>A place for the connection with its first deadline.</summary>
    public Place? TryEnter(long id, CancellationTokenSource connection, long deadline, int cap, out bool refused)
    {
        refused = false;
        var reserved = Interlocked.Increment(ref _count);
        if (reserved > cap)
        {
            Interlocked.Decrement(ref _count);
            Interlocked.Increment(ref _refused);
            refused = true;
            return null;
        }
        if (reserved > Capacity)
        {
            Interlocked.Decrement(ref _count);
            Interlocked.Increment(ref _untracked);
            return null;
        }
        var place = new Place(this, id, connection, deadline);
        if (!_places.TryAdd(connection, place))
        {
            Interlocked.Decrement(ref _count);
            return null;
        }
        EnsureSweeper();
        return place;
    }

    /// <summary>
    /// Moves the deadline of a tracked connection; a connection no longer tracked (authenticated, ended or swept) is left.
    /// </summary>
    public void Advance(CancellationTokenSource connection, long deadline)
    {
        if (_places.TryGetValue(connection, out var place))
            Volatile.Write(ref place.Deadline, deadline);
    }

    /// <summary>Moves the deadline of a tracked connection when <paramref name="deadline"/> is later than the one it has.</summary>
    public void Extend(CancellationTokenSource connection, long deadline)
    {
        if (_places.TryGetValue(connection, out var place) && deadline > Volatile.Read(ref place.Deadline))
            Volatile.Write(ref place.Deadline, deadline);
    }

    /// <summary>Forgets a connection (it authenticated): it is no longer cut by a deadline and frees a cap place.</summary>
    public void Remove(CancellationTokenSource connection)
    {
        if (_places.TryGetValue(connection, out var place))
            Forget(place);
    }

    /// <summary>One pass: a cancelled connection (ending) is forgotten; a connection past its deadline is forgotten and closed.</summary>
    internal int Sweep(bool closeInline = false)
    {
        var now = Now();
        List<Place>? past = null;
        foreach (var (_, place) in _places)
        {
            if (place.Connection.IsCancellationRequested)
            {
                Forget(place);
                continue;
            }
            if (now >= Volatile.Read(ref place.Deadline) && Forget(place))
                (past ??= []).Add(place);
        }
        if (past is null)
            return 0;
        foreach (var place in past)
        {
            if (closeInline)
                Close(place);
            else
                ThreadPool.UnsafeQueueUserWorkItem(static state => state.Owner.CloseSafely(state.Place), (Owner: this, Place: place),
                    preferLocal: false);
        }
        return past.Count;
    }

    internal bool Forget(Place place)
    {
        if (!_places.TryRemove(new KeyValuePair<CancellationTokenSource, Place>(place.Connection, place)))
            return false;
        Interlocked.Decrement(ref _count);
        return true;
    }

    internal void LineRefused(long id, int cap)
    {
        var refused = Refused;
        if (_refuseLines.TryPass(out var hidden))
            ConsoleLog.Info($"{_service}[{id}] closed: over the pre-auth cap of {cap} unauthenticated connections on the port" +
                (hidden > 0 ? $" ({hidden} more not shown)" : "") + $" (preAuthCap; {refused} refused since the start).");
    }

    private void Close(Place place)
    {
        if (place.Connection.IsCancellationRequested)
            return;
        var closed = Interlocked.Increment(ref _closed);
        if (_closeLines.TryPass(out var hidden))
            ConsoleLog.Info($"{_service}[{place.Id}] closed: unauthenticated past its pre-auth deadline" +
                (hidden > 0 ? $" ({hidden} more not shown)" : "") + $" (preAuthDeadline; {closed} closed since the start).");
        try
        {
            place.Connection.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
        catch (AggregateException exception)
        {
            ConsoleLog.Warning($"{_service}[{place.Id}] pre-auth close: {exception.InnerException?.Message ?? exception.Message}");
        }
    }

    private void CloseSafely(Place place)
    {
        try
        {
            Close(place);
        }
        catch (Exception exception)
        {
            LastChance.Warning($"{_service}[{place.Id}] pre-auth close failed: {exception.GetType().Name}: {exception.Message}");
        }
    }

    private void EnsureSweeper()
    {
        if (_held || Volatile.Read(ref _sweeper) is not null)
            return;
        lock (_timerGate)
        {
            if (_held || _sweeper is not null)
                return;
            using (ExecutionContext.SuppressFlow())
                _sweeper = new Timer(static state => ((PreAuthRegistry)state!).SweepSafely(), this, SweepPeriod, SweepPeriod);
        }
    }

    internal bool HasSweeper
    {
        get
        {
            lock (_timerGate)
                return _sweeper is not null;
        }
    }

    internal void HoldSweeper(bool hold)
    {
        Timer? sweeper = null;
        lock (_timerGate)
        {
            _held = hold;
            if (hold)
            {
                sweeper = _sweeper;
                _sweeper = null;
            }
        }
        sweeper?.Dispose();
    }

    private void SweepSafely()
    {
        try
        {
            Sweep();
        }
        catch (Exception exception)
        {
            LastChance.Warning($"{_service} pre-auth sweep failed: {exception.GetType().Name}: {exception.Message}");
        }
    }
}
