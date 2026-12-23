using System.Collections.Concurrent;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle.Split;

/// <summary>The entry of a Campaign player into the Battle process.</summary>
internal sealed partial class PveGameLink
{
    /// <summary>One placed player waiting for its RetireSource: its launch and its cap.</summary>
    internal sealed record SoloMember(SoloLaunch Launch, long CapAt);

    private readonly ConcurrentDictionary<long, SoloMember> _members = new();
    private readonly LinkTtlCache<string, RetiredMessage> _decisions = new(LinkMatchRoutes.AnswerLife, LinkMatchRoutes.RetiredCapacity);
    private long _retired, _capped, _sourceClosed, _mismatches;

    /// <summary>Players placed in the Battle process waiting for their RetireSource.</summary>
    public int Members => _members.Count;

    public bool IsMember(long connection) => _members.ContainsKey(connection);

    /// <summary>Game connections closed by a RetireSource.</summary>
    public long Retired => Interlocked.Read(ref _retired);

    /// <summary>Game connections closed by the 0xB cap.</summary>
    public long Capped => Interlocked.Read(ref _capped);

    /// <summary>SoloRevoke (sourceClosed) sent: a Game connection closed before its RetireSource.</summary>
    public long SourceClosedSent => Interlocked.Read(ref _sourceClosed);

    /// <summary>RetireSource answered mismatch (the connection waits for another launch).</summary>
    public long Mismatches => Interlocked.Read(ref _mismatches);

    private void AddMember(SoloLaunch launch, long capAt) =>
        _members[launch.Admission.SourceConnectionId] = new SoloMember(launch, capAt);

    /// <summary>Whether the player of <paramref name="launch"/> still waits for its RetireSource.</summary>
    private bool IsWaiting(SoloLaunch launch) =>
        _members.TryGetValue(launch.Admission.SourceConnectionId, out var member) && ReferenceEquals(member.Launch, launch);

    public RetiredMessage? RetireSource(RetireSourceMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var connection = message.SourceConnectionId;
        if (_decisions.TryGet(LinkMatchKeys.Retire(message.GameEpoch, connection, message.Generation), out var kept))
            return kept;
        if (!_members.TryGetValue(connection, out var member))
            return null;
        RetiredMessage Answer(bool done, string reason) => new(message.GameEpoch, connection, message.Generation, done, reason);
        var admission = member.Launch.Admission;
        if (admission.Generation != message.Generation || admission.AccountId != message.AccountId ||
            admission.CharacterId != message.CharacterId || admission.RoomId != message.RoomId)
        {
            Interlocked.Increment(ref _mismatches);
            _lines.Warn("retire-mismatch", $"Battle link (town): RetireSource for Game[{connection}] names another launch than the Campaign " +
                $"battle waiting there (generation {message.Generation}, there {admission.Generation}); not retired.");
            return Answer(false, LinkWords.Mismatch);
        }
        if (_members.TryRemove(KeyValuePair.Create(connection, member)))
        {
            Interlocked.Increment(ref _retired);
            // testing.battleTell: the character is away in a battle from here on (BattleTell); off: nothing.
            if (Legacy.Server.Game.BattleTell.On) Legacy.Server.Game.BattleTell.Leaving(connection, admission);
            // testing.party retail: the member is marked as leaving for its battle before its socket closes (SocialPresence); off: nothing.
            if (Legacy.Server.Game.Party.On) Legacy.Server.Game.SocialPresence.LeavingForBattle(connection, admission);
            _matches?.ShutdownForSolo(connection);
            if (!_client.Retire.TryWrite(() => RetireHere(admission)))
                _lines.Warn("retire-full", $"Battle link (town): the retire queue is full; Game[{connection}] was shut down and ends by itself.");
        }
        return Answer(true, LinkWords.Retired);
    }

    /// <summary>
    /// On the retire thread: the registry's retire of the launch (it removes the registration and cancels the connection).
    /// </summary>
    private void RetireHere(BattleAdmission admission)
    {
        if (_matches is { } matches)
        {
            matches.RetireForSolo(admission);
            return;
        }
        try
        {
            _connections.TryRetire(admission);
        }
        catch (ObjectDisposedException)
        {
        }
    }

    /// <summary>
    /// On the retire thread: every player past its cap is closed (Shutdown, then the retire), the decision kept as the answer to a
    /// RetireSource that comes later.
    /// </summary>
    private void TickMembers(long now)
    {
        foreach (var (connection, member) in _members)
        {
            var admission = member.Launch.Admission;
            if (member.CapAt <= now)
            {
                if (!_members.TryRemove(KeyValuePair.Create(connection, member)))
                    continue;
                _decisions.Set(LinkMatchKeys.Retire(Epoch, connection, admission.Generation),
                    new RetiredMessage(Epoch, connection, admission.Generation, true, LinkWords.Retired));
                Interlocked.Increment(ref _capped);
                // testing.battleTell: the character is away in a battle from here on (BattleTell); off: nothing.
                if (Legacy.Server.Game.BattleTell.On) Legacy.Server.Game.BattleTell.Leaving(connection, admission);
                // testing.party retail: the member is marked as leaving for its battle before its socket closes (SocialPresence); off:
                // nothing.
                if (Legacy.Server.Game.Party.On) Legacy.Server.Game.SocialPresence.LeavingForBattle(connection, admission);
                _matches?.ShutdownForSolo(connection);
                RetireHere(admission);
                _lines.Warn("cap", $"Game[{connection}]: no RetireSource for Campaign battle {member.Launch.LaunchId} within " +
                    $"{Settings.RetireCapSeconds} s of its decision (0xB cap); the town closed the connection.");
                continue;
            }
            if (IsCurrent(admission) || !_members.TryRemove(KeyValuePair.Create(connection, member)))
                continue;
            // A battle that already left the Battle process (SoloClosed, a reconcile's lost) has nothing there to revoke.
            if (!_launches.TryRemove(KeyValuePair.Create(member.Launch.LaunchId, member.Launch)))
                continue;
            Interlocked.Increment(ref _sourceClosed);
            Revoke(member.Launch.LaunchId, LinkPveWords.SourceClosed);
            if (_lines.For("source-closed").Admit($"Game[{connection}]: the Game connection of Campaign battle {member.Launch.LaunchId} " +
                    "closed before its RetireSource; SoloRevoke (sourceClosed) sent to the Battle process.") is { } line)
                ConsoleLog.Info(line);
        }
    }
}
