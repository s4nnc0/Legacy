using System.Collections.Concurrent;
using System.Net.Sockets;
using Legacy.Server.Diagnostics;
using Legacy.Server.Game;

namespace Legacy.Server.Battle.Split;

/// <summary>The entry of a launched member into the Battle process.</summary>
internal sealed partial class GameMatchLink
{
    /// <summary>One launched member waiting for its RetireSource: the town's admission, its match and its cap.</summary>
    internal sealed record RemoteMember(BattleAdmission Admission, Guid MatchId, long CapAt);

    /// <summary>One open Game connection: its session (account and character as they are now), socket and cancellation.</summary>
    internal sealed class Source(GameMatchLink owner, GameSessionContext session, Socket socket, CancellationTokenSource connection)
        : IDisposable
    {
        private int _disposed;

        public GameSessionContext Session { get; } = session;
        public Socket Socket { get; } = socket;
        public CancellationTokenSource Connection { get; } = connection;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                owner.Closed(this);
        }
    }

    private readonly ConcurrentDictionary<long, RemoteMember> _members = new();
    private readonly ConcurrentDictionary<long, Source> _sources = new();
    private long _capped, _retiredBySocket, _retiredBySource, _sourceClosed;

    /// <summary>Members closed by the 0xB cap.</summary>
    public long Capped => Interlocked.Read(ref _capped);

    /// <summary>Members retired by their RetireSource (Shutdown on the reader, the retire on the retire thread).</summary>
    public long RetiredBySource => Interlocked.Read(ref _retiredBySource);

    /// <summary>Retires whose launch entry was gone (the connection was ended by its own cancellation).</summary>
    public long RetiredBySocket => Interlocked.Read(ref _retiredBySocket);

    /// <summary>SourceClosed messages sent (a member's Game connection ended before its RetireSource).</summary>
    public long SourceClosedSent => Interlocked.Read(ref _sourceClosed);

    public int Members => _members.Count;

    public bool IsMember(long connection) => _members.ContainsKey(connection);

    public int Sources => _sources.Count;

    /// <summary>The Game connection's lease (<see cref="GameSources.Track"/>).</summary>
    internal IDisposable Track(GameSessionContext session, Socket socket, CancellationTokenSource connection)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(socket);
        ArgumentNullException.ThrowIfNull(connection);
        var source = new Source(this, session, socket, connection);
        _sources[session.ConnectionId] = source;
        return source;
    }

    /// <summary>The Game connection ended: a member of it still waiting for its RetireSource is told to the Battle process.</summary>
    private void Closed(Source source)
    {
        var connection = source.Session.ConnectionId;
        _sources.TryRemove(KeyValuePair.Create(connection, source));
        if (!_members.TryRemove(connection, out var member))
            return;
        var admission = member.Admission;
        Interlocked.Increment(ref _sourceClosed);
        SendingHook?.Invoke();
        LinkMatchSend.SourceClosed(_client, new SourceClosedMessage(Epoch, member.MatchId, admission.AccountId, admission.CharacterId,
            admission.SourceConnectionId, admission.Generation));
    }

    /// <summary>A launched member of a placed match (a later launch of the same connection replaces it).</summary>
    private void AddMember(BattleAdmission admission, Guid matchId, long capAt) =>
        _members[admission.SourceConnectionId] = new RemoteMember(admission, matchId, capAt);

    private void RemoveMembers(Guid matchId)
    {
        foreach (var (connection, member) in _members)
            if (member.MatchId == matchId)
                _members.TryRemove(KeyValuePair.Create(connection, member));
    }

    public RetiredMessage RetireSource(RetireSourceMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        RetiredMessage Answer(bool done, string reason) =>
            new(message.GameEpoch, message.SourceConnectionId, message.Generation, done, reason);
        var connection = message.SourceConnectionId;
        if (_members.TryGetValue(connection, out var member))
        {
            var admission = member.Admission;
            if (admission.Generation != message.Generation || admission.AccountId != message.AccountId ||
                admission.CharacterId != message.CharacterId || admission.RoomId != message.RoomId)
            {
                _lines.Warn("retire-mismatch", $"Battle link (town): RetireSource for Game[{connection}] names another launch than " +
                    $"the one waiting there (generation {message.Generation}, there {admission.Generation}); not retired.");
                return Answer(false, LinkWords.Mismatch);
            }
            if (_members.TryRemove(KeyValuePair.Create(connection, member)))
            {
                Interlocked.Increment(ref _retiredBySource);
                // testing.battleTell: the character is away in a battle from here on (BattleTell); off: nothing.
                if (Legacy.Server.Game.BattleTell.On) Legacy.Server.Game.BattleTell.Leaving(connection, admission);
                // testing.party retail: the member is marked as leaving for its battle before its socket closes (SocialPresence); off:
                // nothing.
                if (Legacy.Server.Game.Party.On) Legacy.Server.Game.SocialPresence.LeavingForBattle(connection, admission);
                Shutdown(connection);
                if (!_client.Retire.TryWrite(() => RetireHere(admission)))
                    _lines.Warn("retire-full", $"Battle link (town): the retire queue is full; Game[{connection}] was shut down " +
                        "and ends by itself.");
            }
            return Answer(true, LinkWords.Retired);
        }
        if (_sources.TryGetValue(connection, out var source) &&
            (source.Session.AccountId != message.AccountId || source.Session.CharacterId != message.CharacterId))
        {
            _lines.Warn("retire-mismatch", $"Battle link (town): RetireSource for Game[{connection}] names character " +
                $"{message.CharacterId}, the connection is character {source.Session.CharacterId}; not retired.");
            return Answer(false, LinkWords.Mismatch);
        }
        return Answer(true, LinkWords.Gone);
    }

    /// <summary>Socket.Shutdown of a Game connection (both ways: the FIN leaves now); false when it is not open here.</summary>
    private bool Shutdown(long connection)
    {
        if (!_sources.TryGetValue(connection, out var source))
            return false;
        try
        {
            source.Socket.Shutdown(SocketShutdown.Both);
        }
        catch (Exception exception) when (exception is SocketException or ObjectDisposedException)
        {
        }
        return true;
    }

    /// <summary>
    /// On the retire thread: the registry's retire of the launch (it removes the registration and cancels the connection).
    /// </summary>
    private void RetireHere(BattleAdmission admission)
    {
        try
        {
            if (_connections.TryRetire(admission))
                return;
        }
        catch (ObjectDisposedException)
        {
            return;
        }
        if (!_sources.TryGetValue(admission.SourceConnectionId, out var source))
            return;
        Interlocked.Increment(ref _retiredBySocket);
        try
        {
            source.Connection.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
        if (_lines.For("retire-socket").Admit($"Game[{admission.SourceConnectionId}] launch {admission.Generation} of room " +
                $"0x{admission.RoomId:X8} is no longer registered; the connection ends on its own cancellation.") is { } line)
            ConsoleLog.Info(line);
    }

    /// <summary>
    /// Once a second on the retire thread: every member past its cap is closed (Shutdown, then the retire), the decision kept as the answer
    /// to a RetireSource that comes later (retired).
    /// </summary>
    internal void CapTick()
    {
        var now = Environment.TickCount64;
        foreach (var (connection, member) in _members)
        {
            if (member.CapAt > now || !_members.TryRemove(KeyValuePair.Create(connection, member)))
                continue;
            var admission = member.Admission;
            _routes.Retired.Set(LinkMatchKeys.Retire(Epoch, connection, admission.Generation),
                new RetiredMessage(Epoch, connection, admission.Generation, true, LinkWords.Retired));
            Interlocked.Increment(ref _capped);
            // testing.battleTell: the character is away in a battle from here on (BattleTell); off: nothing.
            if (Legacy.Server.Game.BattleTell.On) Legacy.Server.Game.BattleTell.Leaving(connection, admission);
            // testing.party retail: the member is marked as leaving for its battle before its socket closes (SocialPresence); off: nothing.
            if (Legacy.Server.Game.Party.On) Legacy.Server.Game.SocialPresence.LeavingForBattle(connection, admission);
            Shutdown(connection);
            RetireHere(admission);
            _lines.Warn("cap", $"Game[{connection}]: no RetireSource for match {member.MatchId} within {Settings.RetireCapSeconds} s " +
                "of the launch (0xB cap); the town closed the connection.");
        }
    }
}
