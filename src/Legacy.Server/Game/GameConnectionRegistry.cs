using Legacy.Server.Battle;

namespace Legacy.Server.Game;

public sealed class GameConnectionRegistry
{
    private sealed record Registration(GameSessionContext Session, Action Retire);

    private sealed class RegistrationLease : IDisposable
    {
        private readonly GameConnectionRegistry _owner;
        private readonly long _connectionId;
        private readonly Registration _registration;
        private int _disposed;

        public RegistrationLease(
            GameConnectionRegistry owner,
            long connectionId,
            Registration registration)
        {
            _owner = owner;
            _connectionId = connectionId;
            _registration = registration;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                _owner.Remove(_connectionId, _registration);
        }
    }

    private readonly object _gate = new();
    private readonly Dictionary<long, Registration> _registrations = [];

    public IDisposable Register(GameSessionContext session, Action retire)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(retire);
        var registration = new Registration(session, retire);
        lock (_gate)
        {
            if (!_registrations.TryAdd(session.ConnectionId, registration))
                throw new InvalidOperationException("Game connection is already registered.");
        }
        return new RegistrationLease(this, session.ConnectionId, registration);
    }

    public bool IsCurrent(BattleAdmission admission)
    {
        ArgumentNullException.ThrowIfNull(admission);
        lock (_gate)
        {
            return _registrations.TryGetValue(admission.SourceConnectionId, out var registration) &&
                Matches(registration.Session, admission);
        }
    }

    public bool TryRetire(BattleAdmission admission)
    {
        ArgumentNullException.ThrowIfNull(admission);
        Action? retire;
        lock (_gate)
        {
            if (!_registrations.TryGetValue(admission.SourceConnectionId, out var registration) ||
                !Matches(registration.Session, admission))
            {
                return false;
            }
            _registrations.Remove(admission.SourceConnectionId);
            retire = registration.Retire;
        }
        // testing.battleTell: the character is away in a battle from here on (BattleTell); off: nothing.
        if (BattleTell.On) BattleTell.Leaving(admission.SourceConnectionId, admission);
        if (Runtime.OnlinePlayers.Active) Runtime.OnlinePlayers.GameRetiredForBattle(admission);
        // testing.party retail: the member leaves for its battle and stays in the party (SocialPresence); off: nothing.
        if (Party.On) SocialPresence.LeavingForBattle(admission.SourceConnectionId, admission);
        retire();
        return true;
    }

    /// <summary>
    /// Closes every other registered Game connection of the same account and character (<see cref="DuplicateLogins"/>); the retire actions
    /// run outside the lock.
    /// </summary>
    public int RetireOtherConnectionsOf(GameSessionContext session)
    {
        ArgumentNullException.ThrowIfNull(session);
        List<Action> retire = [];
        lock (_gate)
        {
            foreach (var (connectionId, registration) in _registrations.ToArray())
            {
                if (connectionId == session.ConnectionId || registration.Session.CharacterId != session.CharacterId ||
                    registration.Session.AccountId != session.AccountId)
                    continue;
                _registrations.Remove(connectionId);
                retire.Add(registration.Retire);
            }
        }
        foreach (var action in retire)
            action();
        return retire.Count;
    }

    /// <summary>
    /// Whether another registered Game connection holds the account and character of <paramref name="session"/>; false for a connection
    /// without a character.
    /// </summary>
    public bool HasOtherConnectionOf(GameSessionContext session)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (session.AccountId <= 0 || session.CharacterId <= 0)
            return false;
        lock (_gate)
        {
            foreach (var (connectionId, registration) in _registrations)
                if (connectionId != session.ConnectionId && registration.Session.CharacterId == session.CharacterId &&
                    registration.Session.AccountId == session.AccountId)
                    return true;
        }
        return false;
    }

    /// <summary>
    /// Closes every registered Game connection of the account (<see cref="Runtime.GameControl"/>'s kick); the retire actions run outside
    /// the lock.
    /// </summary>
    public int RetireAccount(int accountId)
    {
        if (accountId <= 0)
            return 0;
        List<Action> retire = [];
        lock (_gate)
        {
            foreach (var (connectionId, registration) in _registrations.ToArray())
            {
                if (registration.Session.AccountId != accountId)
                    continue;
                _registrations.Remove(connectionId);
                retire.Add(registration.Retire);
            }
        }
        foreach (var action in retire)
        {
            try
            {
                action();
            }
            catch (ObjectDisposedException)
            {
                // The connection ended between the lookup and the close.
            }
        }
        return retire.Count;
    }

    private static bool Matches(GameSessionContext session, BattleAdmission admission)
        => session.AccountId == admission.AccountId &&
           session.CharacterId == admission.CharacterId &&
           (session.FirstBattle.Generation == admission.Generation &&
            session.FirstBattle.Phase == FirstBattlePhase.LaunchScheduled ||
            CampaignRoomProtocol.MatchesLaunch(session, admission) ||
            ArenaProtocol.MatchesLaunch(session, admission));

    private void Remove(long connectionId, Registration registration)
    {
        lock (_gate)
        {
            if (_registrations.TryGetValue(connectionId, out var current) &&
                ReferenceEquals(current, registration))
            {
                _registrations.Remove(connectionId);
            }
        }
    }
}
