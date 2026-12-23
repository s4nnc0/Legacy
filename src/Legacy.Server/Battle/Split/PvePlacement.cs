using System.Globalization;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle.Split;

/// <summary>Where a confirmed Campaign battle goes under <c>battleProcessPve: separate</c>.</summary>
internal sealed class PvePlacement
{
    private readonly IGameLinkClient _link;
    private readonly PveGameSettings _settings;
    private readonly Func<int> _placed;
    private readonly Func<int> _inFlight;
    private readonly object _gate = new();
    private readonly Dictionary<string, long> _reasons = new(StringComparer.Ordinal);
    private string? _linkState = "";
    private long _remote, _local;
    private long _summaryAt = Environment.TickCount64;

    public PvePlacement(IGameLinkClient link, PveGameSettings settings, Func<int> placed, Func<int> inFlight)
    {
        _link = link ?? throw new ArgumentNullException(nameof(link));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _placed = placed ?? throw new ArgumentNullException(nameof(placed));
        _inFlight = inFlight ?? throw new ArgumentNullException(nameof(inFlight));
    }

    public long Remote => Interlocked.Read(ref _remote);

    public long Local => Interlocked.Read(ref _local);

    /// <summary>The local decisions by reason (kind of reason, without numbers).</summary>
    public IReadOnlyDictionary<string, long> Reasons
    {
        get { lock (_gate) return new Dictionary<string, long>(_reasons, StringComparer.Ordinal); }
    }

    internal object Gate => _gate;

    /// <summary>The minute between two count lines.</summary>
    internal long SummaryEveryMs { get; set; } = 60_000;

    /// <summary>The decision for one confirm: null when the battle goes to the Battle process, else why it starts in the town.</summary>
    public string? Decide()
    {
        var (kind, reason) = OfLink();
        string? stateLine = null;
        string? summary = null;
        lock (_gate)
        {
            if (kind is null)
                _remote++;
            else
            {
                _local++;
                _reasons[kind] = _reasons.GetValueOrDefault(kind) + 1;
            }
            if (!string.Equals(kind, _linkState, StringComparison.Ordinal))
            {
                stateLine = kind is null
                    ? (_linkState is "" ? null : "Battle process placement: new Campaign battles go to the Battle process again.")
                    : $"Battle process placement: new Campaign battles start in the town ({reason}).";
                _linkState = kind;
            }
            var now = Environment.TickCount64;
            if (now - _summaryAt >= SummaryEveryMs)
            {
                _summaryAt = now;
                summary = $"Campaign placement: remote {_remote} / local {_local}" + (_reasons.Count == 0 ? "." :
                    $" (reasons: {string.Join(", ", _reasons.OrderBy(item => item.Key, StringComparer.Ordinal).Select(item => $"{item.Key} {item.Value}"))}).");
            }
        }
        if (stateLine is not null)
        {
            if (kind is null)
                ConsoleLog.Info(stateLine);
            else
                ConsoleLog.Warning(stateLine);
        }
        if (summary is not null)
            ConsoleLog.Info(summary);
        return reason;
    }

    /// <summary>The state of the link and of the Battle process (kind without numbers, reason with them).</summary>
    internal (string? Kind, string? Reason) OfLink()
    {
        var mode = _link.Mode;
        if (mode != LinkMode.Place)
            return ($"mode {mode}", $"the link is in mode {mode}: {Clip(_link.ModeReason)}");
        var health = _link.LastHealth;
        var age = _link.HealthAgeMs;
        if (health is null)
            return ("health", "no health heard from the Battle process");
        if (age > _settings.StatusMaxAgeMs)
            return ("health", string.Create(CultureInfo.InvariantCulture,
                $"the last health is {age} ms old (at most {_settings.StatusMaxAgeMs} ms)"));
        if (!health.Accepting)
            return ("accepting", "the Battle process takes no new battle");
        if (health.Wedged)
            return ("wedged", string.Create(CultureInfo.InvariantCulture,
                $"the Battle process is wedged (its pool waited {health.PoolProbeAgeMs} ms)"));
        if (health.TickLagP99Ms > _settings.TickLagLimitMs)
            return ("lag", string.Create(CultureInfo.InvariantCulture,
                $"its timer lag p99 is {health.TickLagP99Ms} ms (at most {_settings.TickLagLimitMs} ms)"));
        if (health.Outbox * 2L >= _settings.OutboxLimit)
            return ("outbox", string.Create(CultureInfo.InvariantCulture,
                $"its outbox holds {health.Outbox} of {_settings.OutboxLimit} messages"));
        if (health.Spill > 0)
            return ("spill", string.Create(CultureInfo.InvariantCulture, $"its spill holds {health.Spill} result(s)"));
        var placed = Math.Max(health.ActiveSolos, _placed());
        var inFlight = _inFlight();
        if (placed + inFlight >= _settings.MaxRemoteSolos)
            return ("full", string.Create(CultureInfo.InvariantCulture,
                $"{placed} Campaign battle(s) there and {inFlight} in flight (at most {_settings.MaxRemoteSolos})"));
        return (null, null);
    }

    private static string Clip(string? text) =>
        text is null ? "(no reason)" : text.Length <= 160 ? text : text[..160] + "…";
}

/// <summary>The limits the town's Campaign half reads from <c>testing.battleProcessLink</c>.</summary>
internal sealed record PveGameSettings(int PublicPort, int CreateTimeoutMs, int SettleCapSeconds, int RetireCapSeconds,
    int ReturnCapSeconds, int StatusMaxAgeMs, int TickLagLimitMs, int OutboxLimit, int MaxRemoteSolos)
{
    /// <summary>The town's own Battle lease of a confirm, and the one the Battle process arms (60 s).</summary>
    public const int HandoffSeconds = Game.FirstBattleWireCodec.HandoffLifetimeSeconds;

    /// <summary>The countdown from the 080A confirm to 6C01 (10 s).</summary>
    public const int CountdownMs = Game.FirstBattleWireCodec.LaunchDelaySeconds * 1000;

    public const int DecisionMarginMs = 500;

    /// <summary>The Results lease of a Campaign battle armed from the Battle process (75 s).</summary>
    public static readonly TimeSpan ResultsLease = TimeSpan.FromSeconds(BattleProcessRules.ResultsLeaseSeconds);

    public static PveGameSettings Of(Configuration.BattleProcessLinkOptions link)
    {
        ArgumentNullException.ThrowIfNull(link);
        return new PveGameSettings(link.PublicPort, link.CreateTimeoutMs, link.SettleCapSeconds, link.RetireCapSeconds,
            link.ReturnCapSeconds, link.StatusMaxAgeMs, link.TickLagLimitMs, link.OutboxLimit, link.MaxRemoteSolos);
    }

    /// <summary>
    /// A SoloRevoke waits for its Ack as long as the Battle process can hold the lease it armed (60 s + createTimeoutMs).
    /// </summary>
    public TimeSpan RevokeLife => TimeSpan.FromMilliseconds(HandoffSeconds * 1000L + CreateTimeoutMs);

    /// <summary>A SoloReturned waits for its Ack at least 80 s and past returnCapSeconds.</summary>
    public TimeSpan ReturnedLife => TimeSpan.FromSeconds(Math.Max(80, ReturnCapSeconds + 4));

    /// <summary>An earlier launch the town gave up is named in the next CreateSolo of its character while its lease can live.</summary>
    public long SupersedeMs => HandoffSeconds * 1000L + CreateTimeoutMs;
}
