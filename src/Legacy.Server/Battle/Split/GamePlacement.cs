using System.Globalization;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle.Split;

/// <summary>Where a launching match goes under battleProcess: separate.</summary>
internal sealed class GamePlacement
{
    private readonly IGameLinkClient _link;
    private readonly GameSplitSettings _settings;
    private readonly Func<int> _placed;
    private readonly Func<int> _inFlight;
    private readonly object _gate = new();
    private readonly Dictionary<string, long> _reasons = new(StringComparer.Ordinal);
    private readonly LinkLineBudgets _lines = new(TimeSpan.FromSeconds(1));
    private string? _linkState = "";
    private long _remote, _local;
    private long _summaryAt = Environment.TickCount64;

    public GamePlacement(IGameLinkClient link, GameSplitSettings settings, Func<int> placed, Func<int> inFlight)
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

    /// <summary>The decision for one launch: null when the match goes to the Battle process, else why it starts in the town.</summary>
    public string? Decide(IReadOnlyList<ArenaParticipant> participants, int members)
    {
        ArgumentNullException.ThrowIfNull(participants);
        var (match, matchReason) = OfMatch(participants, members);
        var (state, stateReason) = match is null ? OfLink() : (null, null);
        var kind = match ?? state;
        var reason = matchReason ?? stateReason;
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
            if (match is null && !string.Equals(state, _linkState, StringComparison.Ordinal))
            {
                stateLine = state is null
                    ? (_linkState is "" ? null : "Battle process placement: new matches go to the Battle process again.")
                    : $"Battle process placement: new matches start in the town ({stateReason}).";
                _linkState = state;
            }
            var now = Environment.TickCount64;
            if (now - _summaryAt >= SummaryEveryMs)
            {
                _summaryAt = now;
                summary = $"Placement: remote {_remote} / local {_local}" + (_reasons.Count == 0 ? "." :
                    $" (reasons: {string.Join(", ", _reasons.OrderBy(item => item.Key, StringComparer.Ordinal).Select(item => $"{item.Key} {item.Value}"))}).");
            }
        }
        if (stateLine is not null)
        {
            if (state is null)
                ConsoleLog.Info(stateLine);
            else
                ConsoleLog.Warning(stateLine);
        }
        if (match is not null)
            _lines.Warn(match, $"Battle process placement: a match starts in the town ({matchReason}).");
        if (summary is not null)
            ConsoleLog.Info(summary);
        return reason;
    }

    /// <summary>What keeps this one match in the town whatever the link: a member without a character or a loadout.</summary>
    private static (string? Kind, string? Reason) OfMatch(IReadOnlyList<ArenaParticipant> participants, int members)
    {
        if (participants.Count != members || participants.Count == 0)
            return ("character", $"{members - participants.Count} of {members} member(s) have no character");
        foreach (var participant in participants)
            if (participant.Loadout is null)
                return ("loadout", $"p{participant.Index} has no frozen loadout");
        return (null, null);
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
        var placed = Math.Max(health.ActiveMatches, _placed());
        var inFlight = _inFlight();
        if (placed + inFlight >= _settings.MaxRemoteMatches)
            return ("full", string.Create(CultureInfo.InvariantCulture,
                $"{placed} match(es) there and {inFlight} in flight (at most {_settings.MaxRemoteMatches})"));
        return (null, null);
    }

    private static string Clip(string? text) =>
        text is null ? "(no reason)" : text.Length <= 160 ? text : text[..160] + "…";
}
