using System.Collections.Concurrent;
using Legacy.Server.Diagnostics;
using Legacy.Server.Game;
using Legacy.Server.Persistence;
using Legacy.Server.Persistence.Gateway;

namespace Legacy.Server.Battle.Split;

/// <summary>One launch whose CreateMatch is on its way.</summary>
internal sealed class RemoteLaunch
{
    public required Guid MatchId { get; init; }
    public required int RoomId { get; init; }
    public required long Generation { get; init; }

    /// <summary>The town's admission of every member (its own connection and generation).</summary>
    public required BattleAdmission[] Admissions { get; init; }

    /// <summary>When the launch began (Environment.TickCount64), for the line of its 6C01.</summary>
    public required long StartedTick { get; init; }

    public required Action<CreatedMessage> Placed { get; init; }
    public required Action<string> Fallback { get; init; }

    /// <summary>What the town forgets of the launch once the match left the Battle process (its room's launch entry).</summary>
    public required Action Forget { get; init; }

    public int[] Characters => Admissions.Select(item => item.CharacterId).ToArray();
}

/// <summary>A match this town placed in the Battle process, from Created until MatchClosed (or until it is lost).</summary>
internal sealed record RemoteMatch(Guid MatchId, Guid BattleEpoch, int RoomId, long Generation, int[] Characters, Action Forget);

internal sealed partial class GameMatchLink : IGameMatchLink, IDisposable
{
    /// <summary>Given-up launches kept per character; at this many the expired ones go before the next is added.</summary>
    private const int GivenUpPrune = 1024;

    private readonly LinkClient _client;
    private readonly GameConnectionRegistry _connections;
    private readonly GameReturnRegistry _returns;
    private readonly IBattleResultGateway _gateway;
    private readonly ResultJournal? _journal;
    private readonly GameMatchRoutes _routes;
    private readonly ConcurrentDictionary<Guid, RemoteLaunch> _pending = new();
    private readonly ConcurrentDictionary<Guid, RemoteMatch> _remote = new();
    private readonly ConcurrentDictionary<int, (Guid Match, long Until)> _givenUp = new();
    private readonly LinkLineBudgets _lines = new(TimeSpan.FromSeconds(1));
    private long _late, _lost, _unlisted, _reconcileRevokes, _resultsRefused;
    private int _disposed;

    public GameMatchLink(LinkClient client, GameSplitSettings settings, GameConnectionRegistry connections, GameReturnRegistry returns,
        IBattleResultGateway gateway, ResultJournal? journal)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        Settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _connections = connections ?? throw new ArgumentNullException(nameof(connections));
        _returns = returns ?? throw new ArgumentNullException(nameof(returns));
        _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
        _journal = journal;
        Placement = new GamePlacement(client, settings, () => _remote.Count, () => _pending.Count);
        Scheduler = new GameLaunchScheduler();
        _routes = LinkMatchRoutes.Install(client, this);
        // testing.battleTell live: the tells into and out of the battles there (LinkTells.cs).
        if (BattleTell.Live) LinkTells.InstallTown(client);
        client.Welcomed = Reconcile;
        client.RetireTick = CapTick;
    }

    public GameSplitSettings Settings { get; }

    public GamePlacement Placement { get; }

    public GameLaunchScheduler Scheduler { get; }

    public GameSettle Settle { get; } = new();

    public GameResultsProxy Proxies { get; } = new();

    internal LinkClient Client => _client;

    internal GameMatchRoutes Routes => _routes;

    /// <summary>The town's process epoch (the GameEpoch of its messages).</summary>
    public Guid Epoch => _client.Self.Epoch;

    public int Pending => _pending.Count;

    public int Placed => _remote.Count;

    /// <summary>Created answers that came after their launch was decided (the match was revoked by then).</summary>
    public long LateCreated => Interlocked.Read(ref _late);

    /// <summary>Placed matches the Battle process no longer had at a Welcome (it restarted).</summary>
    public long Lost => Interlocked.Read(ref _lost);

    /// <summary>
    /// Placed matches the same Battle process (the same epoch) no longer listed at a Welcome: they left while the link was down, their
    /// MatchClosed is on its way (or its lifetime ended).
    /// </summary>
    public long Unlisted => Interlocked.Read(ref _unlisted);

    /// <summary>Revokes sent at a Welcome for matches this town did not place there.</summary>
    public long ReconcileRevokes => Interlocked.Read(ref _reconcileRevokes);

    /// <summary>Results the results queue could not take (the Battle process sends them again).</summary>
    public long ResultsRefused => Interlocked.Read(ref _resultsRefused);

    public bool IsPlaced(Guid match) => _remote.ContainsKey(match);

    public bool IsPending(Guid match) => _pending.ContainsKey(match);

    internal static Action? SendingHook { get; set; }

    /// <summary>
    /// The earlier launches of these players the town gave up (no Created in time, or a refusal) while their leases can still live in the
    /// Battle process.
    /// </summary>
    internal Guid[] SupersededBy(IEnumerable<int> characters)
    {
        var now = Environment.TickCount64;
        var found = new List<Guid>();
        foreach (var character in characters)
        {
            if (!_givenUp.TryGetValue(character, out var entry))
                continue;
            if (entry.Until <= now)
                _givenUp.TryRemove(KeyValuePair.Create(character, entry));
            else if (!found.Contains(entry.Match))
                found.Add(entry.Match);
        }
        return found.Take(LinkMatchLimits.Supersedes).ToArray();
    }

    /// <summary>
    /// Sends the CreateMatch of <paramref name="launch"/> (at most once, never kept) and waits for its answer off this thread: Created,
    /// Refused or the deadline decides it.
    /// </summary>
    public bool TrySend(CreateMatchMessage message, RemoteLaunch launch, out string? problem)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(launch);
        if (message.MatchId != launch.MatchId)
            throw new ArgumentException("The launch is not the request's.", nameof(launch));
        _pending[launch.MatchId] = launch;
        bool sent;
        try
        {
            SendingHook?.Invoke();
            sent = LinkMatchSend.CreateMatch(_client, message, out problem);
        }
        catch
        {
            _pending.TryRemove(launch.MatchId, out _);
            throw;
        }
        if (!sent)
        {
            _pending.TryRemove(launch.MatchId, out _);
            return false;
        }
        if (!Scheduler.TrySchedule(message.DeadlineTick, () => Decide(launch.MatchId, null, LinkWords.Timeout, inline: true), launch: false))
            Decide(launch.MatchId, null, LinkWords.Timeout, inline: true);
        return true;
    }

    public void Created(CreatedMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        Decide(message.MatchId, message, null, inline: false);
    }

    public void Refused(RefusedMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        Decide(message.Id, null, message.Reason ?? LinkWords.Error, inline: false);
    }

    /// <summary>The one decision of a launch (whatever comes first: Created, Refused, the deadline).</summary>
    private void Decide(Guid matchId, CreatedMessage? created, string? refusal, bool inline)
    {
        if (!_pending.TryRemove(matchId, out var launch))
        {
            if (created is not null)
            {
                Interlocked.Increment(ref _late);
                _lines.Warn("late-created", $"Battle link (town): Created for match {matchId} came after its launch was decided; " +
                    "the match is revoked.");
            }
            return;
        }
        if (created is not null)
        {
            Place(launch, created);
            return;
        }
        Revoke(matchId, refusal == LinkWords.Timeout ? LinkWords.Timeout : LinkWords.Cancelled);
        var now = Environment.TickCount64;
        var until = now + Settings.SupersedeMs;
        if (_givenUp.Count >= GivenUpPrune)
            foreach (var (character, entry) in _givenUp)
                if (entry.Until <= now)
                    _givenUp.TryRemove(KeyValuePair.Create(character, entry));
        foreach (var character in launch.Characters)
            _givenUp[character] = (matchId, until);
        _lines.Warn("fallback", $"Game: match {matchId} of room 0x{launch.RoomId:X8} was not placed in the Battle process " +
            $"({(refusal == LinkWords.Timeout ? $"no Created within {Settings.CreateTimeoutMs} ms" : $"refused: {refusal}")}); " +
            "it starts in the town.");
        if (inline || !Scheduler.TrySchedule(Environment.TickCount64, () => launch.Fallback(refusal ?? LinkWords.Error), launch: false))
            launch.Fallback(refusal ?? LinkWords.Error);
    }

    /// <summary>Created: the match is the Battle process's; its members wait for their RetireSource before the 6C01 goes.</summary>
    private void Place(RemoteLaunch launch, CreatedMessage created)
    {
        var characters = launch.Characters;
        _remote[launch.MatchId] = new RemoteMatch(launch.MatchId, created.BattleEpoch, launch.RoomId, launch.Generation, characters,
            launch.Forget);
        var capAt = Environment.TickCount64 + Settings.RetireCapSeconds * 1000L;
        foreach (var admission in launch.Admissions)
            AddMember(admission, launch.MatchId, capAt);
        Settle.RemoteStarted(launch.MatchId, characters);
        try
        {
            launch.Placed(created);
        }
        catch (Exception exception)
        {
            ConsoleLog.Warning($"Game: the launch of match {launch.MatchId} in the Battle process failed after Created " +
                $"({LinkLines.Describe(exception)}); the match is revoked.");
            Revoke(launch.MatchId, LinkWords.Cancelled);
            Forget(launch.MatchId, removeMembers: true);
        }
    }

    private void Revoke(Guid matchId, string reason)
    {
        SendingHook?.Invoke();
        LinkMatchSend.Revoke(_client, new RevokeMessage(matchId, Epoch, reason), Settings.RevokeLife);
    }

    /// <summary>What the town kept for a placed match goes (its stand-ins, its result in flight, its room's launch entry).</summary>
    private RemoteMatch? Forget(Guid matchId, bool removeMembers)
    {
        Proxies.Close(matchId);
        Settle.ResultReceived(matchId);
        if (removeMembers)
            RemoveMembers(matchId);
        if (!_remote.TryRemove(matchId, out var match))
            return null;
        match.Forget();
        return match;
    }

    public void MatchClosed(MatchClosedMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var match = Forget(message.MatchId, removeMembers: true);
        ConsoleLog.Info($"Battle link (town): match {message.MatchId} left the Battle process ({message.Reason}); " +
            (match is null ? "the town kept nothing of it." : $"room 0x{match.RoomId:X8} launch {match.Generation} forgotten."));
    }

    /// <summary>
    /// After every Welcome, on the link's writer thread before its first frame: a match of this town alive there that the town did not
    /// place (it gave it up, or never knew it) is revoked.
    /// </summary>
    internal void Reconcile(Guid battleEpoch, IReadOnlyList<LiveEntry> live)
    {
        ArgumentNullException.ThrowIfNull(live);
        // testing.battleTell live: the tells kept while the link was down (LinkTells.cs).
        if (BattleTell.Live) BattleTell.LinkUp();
        var listed = new HashSet<Guid>();
        var revoked = 0;
        foreach (var entry in live)
        {
            if (entry is null || entry.Kind != LinkWords.KindMatch)
                continue;
            listed.Add(entry.Id);
            if (entry.GameEpoch != Epoch || _remote.ContainsKey(entry.Id) || _pending.ContainsKey(entry.Id))
                continue;
            Revoke(entry.Id, LinkWords.Reconcile);
            revoked++;
        }
        var lost = new List<RemoteMatch>();
        var unlisted = new List<RemoteMatch>();
        foreach (var (id, match) in _remote)
        {
            if (listed.Contains(id))
                continue;
            if (match.BattleEpoch == battleEpoch)
                unlisted.Add(match);
            else if (Forget(id, removeMembers: false) is { } gone)
                lost.Add(gone);
        }
        foreach (var match in unlisted)
            AwaitClose(match);
        Interlocked.Add(ref _reconcileRevokes, revoked);
        Interlocked.Add(ref _lost, lost.Count);
        Interlocked.Add(ref _unlisted, unlisted.Count);
        if (revoked > 0)
            ConsoleLog.Info($"Battle link (town): {revoked} match(es) alive in the Battle process (epoch {battleEpoch:D}) were not " +
                "placed by this town; revoked.");
        foreach (var match in lost.Take(8))
            ConsoleLog.Warning($"Battle link (town): match {match.MatchId} (room 0x{match.RoomId:X8}) is lost with the Battle " +
                $"process {match.BattleEpoch:D} (now {battleEpoch:D}); its launch is forgotten.");
        if (lost.Count > 8)
            ConsoleLog.Warning($"Battle link (town): {lost.Count - 8} more match(es) lost with the Battle process.");
        foreach (var match in unlisted.Take(8))
            ConsoleLog.Info($"Battle link (town): match {match.MatchId} (room 0x{match.RoomId:X8}) is not listed by the Battle process " +
                $"{battleEpoch:D} (the same process): it left while the link was down; its MatchClosed is awaited for " +
                $"{Settings.UnlistedLife.TotalSeconds:0} s.");
        if (unlisted.Count > 8)
            ConsoleLog.Info($"Battle link (town): {unlisted.Count - 8} more placed match(es) not listed by the same Battle process.");
    }

    /// <summary>An unlisted match waits for its MatchClosed on a launch thread's timer (at once when the timers are full).</summary>
    private void AwaitClose(RemoteMatch match)
    {
        var due = Environment.TickCount64 + (long)Settings.UnlistedLife.TotalMilliseconds;
        if (!Scheduler.TrySchedule(due, () => ForgetUnlisted(match), launch: false))
            ForgetUnlisted(match);
    }

    /// <summary>No MatchClosed came for an unlisted match: its launch is forgotten; its stand-ins end on their own.</summary>
    private void ForgetUnlisted(RemoteMatch match)
    {
        if (!_remote.TryRemove(KeyValuePair.Create(match.MatchId, match)))
            return;
        Settle.ResultReceived(match.MatchId);
        match.Forget();
        ConsoleLog.Info($"Battle link (town): no MatchClosed came for match {match.MatchId} (room 0x{match.RoomId:X8}) within " +
            $"{Settings.UnlistedLife.TotalSeconds:0} s; its launch is forgotten.");
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        _client.Welcomed = null;
        _client.RetireTick = null;
        Scheduler.Dispose();
        Proxies.Clear();
        _pending.Clear();
        _remote.Clear();
        _members.Clear();
        _sources.Clear();
    }
}
