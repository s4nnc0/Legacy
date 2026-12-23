using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Game;

namespace Legacy.Server.Battle.Split;

/// <summary>One Campaign battle of the Battle process (one player) from the link's side.</summary>
internal sealed class BattleRemoteSolo
{
    /// <summary>The wait of the Battle protocol's own terminal answer before 64:02 (BattleProtocolResult.Terminal, 500 ms).</summary>
    public static readonly TimeSpan TerminalDelay = TimeSpan.FromMilliseconds(500);

    private readonly object _gate = new();
    private readonly BattlePveLink _link;
    private readonly CancellationTokenSource _timers = new();
    private IDisposable? _standIn;
    private bool _retired, _closed, _finishSent, _released, _connectionClosed, _returned, _unarmed, _spilled;
    private long _finishedTick, _heldTick, _connection;
    private string? _armed;
    private bool _leaseTook;
    private byte[][]? _held;
    private byte _outcome;

    public BattleRemoteSolo(BattlePveLink link, CreateSoloMessage message, Guid? storage, long surrogate, CampaignBattlePlan plan,
        Character character)
    {
        _link = link;
        LaunchId = message.LaunchId;
        GameEpoch = message.GameEpoch;
        GameProcessId = message.GameProcessId;
        Storage = storage;
        BattleKey = message.BattleKey;
        Town = message.Lease.Admission;
        Token = message.Lease.Token.ToArray();
        Address = message.Lease.Address;
        Surrogate = surrogate;
        Admission = new BattleAdmission(Town.AccountId, Town.CharacterId, Town.RoomId, surrogate, Town.Generation);
        Plan = plan;
        Character = character;
        CreatedTick = Environment.TickCount64;
        Players = [(surrogate, Town.AccountId, Town.CharacterId)];
    }

    public Guid LaunchId { get; }
    public Guid GameEpoch { get; }

    /// <summary>The town process that launched it: the storage keys its record by this process.</summary>
    public Guid GameProcessId { get; }

    /// <summary>The town's storage the result belongs to (the Hello of the link the battle came on).</summary>
    public Guid? Storage { get; }

    public long BattleKey { get; }

    /// <summary>The town's admission: its own Game connection, the room handle and the seeded generation.</summary>
    public LinkAdmission Town { get; }

    /// <summary>The Battle login's token (the town arms the Results login with it).</summary>
    public byte[] Token { get; }

    /// <summary>The client's address the town expects (never in a line).</summary>
    public string Address { get; }

    public long Surrogate { get; }

    /// <summary>The Battle process's admission: the town's room and generation with the surrogate connection.</summary>
    public BattleAdmission Admission { get; }

    public int AccountId => Town.AccountId;
    public int CharacterId => Town.CharacterId;
    public int RoomId => Town.RoomId;
    public long Generation => Town.Generation;
    public CampaignBattlePlan Plan { get; }

    /// <summary>The character as the battle reads it (the bootstrap record and the one copy it wears).</summary>
    public Character Character { get; }

    public long CreatedTick { get; }

    /// <summary>The copy of the launch the mirror's checks read (<see cref="ArenaProtocol.MirrorLaunchForBattleProcess"/>).</summary>
    public (long Connection, int Account, int Character)[] Players { get; }

    public bool Closed { get { lock (_gate) return _closed; } }

    /// <summary>The battle's timers: cancelled when it leaves, so a battle that left keeps no wait (and no plan) alive.</summary>
    public CancellationToken Timers => _timers.Token;

    /// <summary>The Battle connection of the battle, known once its end is held (0 before).</summary>
    public long Connection { get { lock (_gate) return _connection; } }

    /// <summary>
    /// For Welcome: finished once the end was made (sent or not), playing once the bootstrap retired the source, else waiting.
    /// </summary>
    public string Phase
    {
        get
        {
            lock (_gate)
                return _finishSent || _unarmed ? LinkWords.PhaseFinished : _retired ? LinkWords.PhasePlaying : LinkWords.PhaseWaiting;
        }
    }

    /// <summary>The stand-in's registration in the mirror (set once at the creation).</summary>
    public void UseStandIn(IDisposable standIn)
    {
        lock (_gate)
            _standIn = standIn;
    }

    // ---- the Battle login

    /// <summary>
    /// The stand-in's retirement (GameConnectionRegistry.TryRetire one second after the bootstrap): the registry has dropped it already.
    /// </summary>
    public void Retire()
    {
        lock (_gate)
        {
            _standIn = null;
            _retired = true;
        }
        _link.Counters.CountRetire();
        try
        {
            _link.Sends.RetireSource(new RetireSourceMessage(GameEpoch, AccountId, CharacterId, RoomId, Town.SourceConnectionId, Generation),
                _link.Times.Linger);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _link.Counters.CountRetireFault();
            _link.Lines.Error("retire-source", $"Battle process: Campaign battle {LaunchId}: RetireSource for character {CharacterId} " +
                $"could not be queued ({LinkLines.Describe(exception)}); the town's source Game connection is not retired; the battle " +
                "plays on.");
        }
    }

    /// <summary>The town's answer to RetireSource: mismatch closes the Battle connection (another player holds that source).</summary>
    public void OnRetired(RetiredMessage message)
    {
        if (message.Done)
            return;
        _link.Lines.Warn("retired-" + message.Reason, $"Battle process: Campaign battle {LaunchId}: the town did not retire the " +
            $"source of character {CharacterId} ({message.Reason})" + (message.Reason == LinkWords.Mismatch
                ? "; its Battle connection is closed."
                : "."));
        if (message.Reason == LinkWords.Mismatch)
            CloseConnection("its source Game connection belongs to another player");
    }

    /// <summary>SoloFinished of <paramref name="result"/>.</summary>
    public SoloFinishedMessage FinishMessage(CampaignBattleResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var finishedTick = Environment.TickCount64;
        return new SoloFinishedMessage(LaunchId, GameEpoch, _link.Sends.BattleEpoch, finishedTick,
            finishedTick + (long)_link.Times.SettleCap.TotalMilliseconds, LinkPveMap.ToLink(result),
            LinkPveMap.ToLink(LinkPveMap.Entry(result, BattleKey, GameProcessId)), LinkPveMap.Front(Plan, result), LinkPveMap.RewardOf(result),
            new LinkSoloArm(Town, Token, Address), false);
    }

    /// <summary>The end went to the town (the outbox holds it until SoloArmed and SoloDurable): the arming deadline runs.</summary>
    public void Finish(SoloFinishedMessage message)
    {
        lock (_gate)
        {
            if (_finishSent || _unarmed)
                return;
            _finishSent = true;
            _finishedTick = message.FinishedTick;
            _outcome = message.Result.Outcome;
        }
        _link.Counters.CountFinished();
        _link.Later(TimeSpan.FromMilliseconds(Math.Max(0, message.ArmByTick - Environment.TickCount64)) + _link.Times.SettleGrace,
            SettleCapPassed, $"the arming deadline of Campaign battle {LaunchId}", Timers);
        _link.Later(_link.Times.Linger, () => Leave(LinkPveWords.Finished), $"the linger of Campaign battle {LaunchId}", Timers);
    }

    /// <summary>
    /// The end did not reach the outbox: its replay is in the spill alone (<paramref name="spilled"/>; the town gets it after the next
    /// handshake, without its arming) or it is lost.
    /// </summary>
    public void FinishUnarmed(bool spilled)
    {
        lock (_gate)
        {
            if (_finishSent || _unarmed || _closed)
                return;
            _unarmed = true;
            _spilled = spilled;
        }
        _link.Later(_link.Times.Linger, () => Leave(spilled ? LinkPveWords.Finished : LinkWords.Lost),
            $"the linger of Campaign battle {LaunchId}", Timers);
    }

    public bool Hold(long connection, byte outcome)
    {
        byte[][] packets =
        [
            CampaignBattleCodec.BuildOutcome(outcome),
            TutorialStageCodec.BuildSettlement(BattleOpcode.BattleResultPrimary),
            TutorialStageCodec.BuildSettlement(BattleOpcode.BattleResultSecondary),
        ];
        bool unarmed;
        lock (_gate)
        {
            if (!(_finishSent || _unarmed) || _held is not null || _closed)
                return false;
            _held = packets;
            _heldTick = Environment.TickCount64;
            _connection = connection;
            unarmed = _unarmed;
        }
        if (unarmed)
        {
            // The packets so far leave first (the read loop writes them after this call), then the connection closes.
            _link.Later(TerminalDelay, CloseUnarmed, $"the close of Campaign battle {LaunchId}", Timers);
            return true;
        }
        _link.Counters.CountHeld();
        Decide();
        return true;
    }

    /// <summary>The close of a battle whose end did not reach the outbox: no 64:02, since nothing arms its Results.</summary>
    private void CloseUnarmed()
    {
        bool spilled;
        lock (_gate)
        {
            if (_connectionClosed || _closed)
                return;
            spilled = _spilled;
        }
        _link.Counters.CountUnarmed();
        CloseConnection("its end did not reach the town");
        _link.Lines.Warn("unarmed", $"Battle process: Campaign battle {LaunchId}: its end did not reach the link's outbox (" +
            (spilled ? "it waits in the spill for the town" : "it is lost") + "), so nothing arms its Results; its Battle connection " +
            "is closed without 64:02.");
    }

    /// <summary>SoloArmed: armed or error release the held packets (error with a warning); late or replay close the connection.</summary>
    public void OnArmed(SoloArmedMessage message)
    {
        lock (_gate)
        {
            if (_armed is not null || _closed)
                return;
            _armed = message.Outcome;
            _leaseTook = message.Armed;
        }
        if (message.Outcome == LinkWords.ArmError)
            _link.Lines.Warn("armed-error", $"Battle process: the town's arming of Campaign battle {LaunchId} failed; 64:02 goes all " +
                "the same (the Results login is refused).");
        else if (message.Outcome == LinkWords.Armed && !message.Armed)
            _link.Lines.Warn("armed-lease", $"Battle process: Campaign battle {LaunchId}: the town's Results lease did not take; 64:02 " +
                "goes all the same (the Results login is refused).");
        Decide();
    }

    /// <summary>SoloDurable: refused is one error line (the town's rejected file keeps the result); the link drops it.</summary>
    public void OnDurable(SoloDurableMessage message)
    {
        if (message.Outcome == LinkWords.Refused)
            _link.Lines.Error("durable-refused", $"Battle process: the town refused the result of Campaign battle {LaunchId}; the Battle " +
                "process drops it.");
    }

    /// <summary>
    /// With the held packets and the town's answer both in: the release at the end plus <see cref="TerminalDelay"/> or now, whichever is
    /// later (armed, error), or the close without 64:02 (late, replay).
    /// </summary>
    private void Decide()
    {
        bool release = false, close = false;
        long delay = 0;
        string? armed;
        lock (_gate)
        {
            armed = _armed;
            // An end that did not reach the outbox never gets 64:02, whatever answer comes (its own close follows).
            if (_held is null || armed is null || _released || _connectionClosed || _closed || _unarmed)
                return;
            if (armed is LinkWords.Armed or LinkWords.ArmError)
            {
                _released = release = true;
                delay = Math.Max(0, _heldTick + (long)TerminalDelay.TotalMilliseconds - Environment.TickCount64);
            }
            else
                close = true;
        }
        if (release)
            _link.Later(TimeSpan.FromMilliseconds(delay), Release, $"the 64:02 of Campaign battle {LaunchId}", Timers);
        else if (close)
        {
            _link.Lines.Warn("armed-" + armed, $"Battle process: the town answered {armed} for Campaign battle {LaunchId}: no 64:02; " +
                "its Battle connection is closed.");
            CloseConnection($"the town answered {armed}");
        }
    }

    /// <summary>The held 64:02, 64:03 and 64:04 in one push; then the Results return window runs.</summary>
    private void Release()
    {
        byte[][] packets;
        long connection, ended;
        bool leaseTook;
        string? armed;
        lock (_gate)
        {
            if (_held is null || _connectionClosed || _closed)
                return;
            packets = _held;
            connection = _connection;
            ended = _heldTick;
            leaseTook = _leaseTook;
            armed = _armed;
        }
        if (!ArenaBattleChannel.TrySend(connection, packets))
        {
            _link.Counters.CountReleaseFault();
            _link.Lines.Warn("release", $"Battle[{connection}] Campaign battle {LaunchId}: 64:02 could not be queued (the connection " +
                "has gone).");
            return;
        }
        _link.Counters.CountReleased();
        ConsoleLog.Info($"Battle[{connection}] Campaign battle {LaunchId}: 64:02 (code {_outcome}), 64:03 and 64:04 released " +
            $"{Environment.TickCount64 - ended} ms after the end (town: {armed}, Results lease {(leaseTook ? "armed" : "not armed")}).");
        _link.Later(_link.Times.ReturnCap, ReturnCapPassed, $"the Results return of Campaign battle {LaunchId}", Timers);
    }

    private void SettleCapPassed()
    {
        lock (_gate)
        {
            if (_armed is not null || _connectionClosed || _closed)
                return;
        }
        _link.Counters.CountSettleCap();
        _link.Lines.Warn("settle-cap", $"Battle process: Campaign battle {LaunchId}: the town did not arm the Results within " +
            $"{_link.Times.SettleCap.TotalSeconds:0} s; its Battle connection is closed without 64:02; the result is kept and goes to " +
            "the town when it takes it.");
        CloseConnection("its Results were not armed in time");
    }

    private void ReturnCapPassed()
    {
        lock (_gate)
        {
            if (_returned || _connectionClosed || _closed)
                return;
        }
        _link.Counters.CountReturnCap();
        _link.Lines.Warn("return-cap", $"Battle process: Campaign battle {LaunchId}: no Results login {_link.Times.ReturnCap.TotalSeconds:0} s " +
            "after 64:02; its Battle connection is closed.");
        CloseConnection("no Results login in time");
    }

    /// <summary>SoloReturned: the character logged in to Results in town; its Battle connection closes now.</summary>
    public bool Returned(int accountId, int characterId)
    {
        if (accountId != AccountId || characterId != CharacterId)
            return false;
        lock (_gate)
        {
            if (_returned)
                return false;
            _returned = true;
        }
        CloseConnection($"character {characterId} returned to the Game server");
        return true;
    }

    /// <summary>The Battle connection of the battle closes (once): by its outlet when the end is held, else by its character.</summary>
    private void CloseConnection(string why)
    {
        long connection;
        lock (_gate)
        {
            if (_connectionClosed)
                return;
            _connectionClosed = true;
            connection = _connection;
        }
        _link.CloseBattleConnection(this, connection, why);
    }

    // ---- the town's withdrawal, the expiry, the leave

    /// <summary>
    /// SoloRevoke or a superseding launch: a battle nobody logged in to (its lease still unused) leaves at once; one with its player in it
    /// plays on.
    /// </summary>
    public bool Withdraw(string reason)
    {
        if (_link.Handoffs.TryRevoke(CharacterId, Generation))
        {
            Leave(reason == LinkWords.Superseded ? LinkWords.Superseded : LinkWords.Revoked);
            return true;
        }
        if (reason == LinkPveWords.SourceClosed)
            DropStandIn();
        bool retired;
        lock (_gate)
            retired = _retired;
        _link.Lines.Warn("revoke-live", retired
            ? $"Battle process: Campaign battle {LaunchId} is withdrawn ({reason}) with its player in it; it plays on."
            : $"Battle process: Campaign battle {LaunchId} is withdrawn ({reason}) after its Battle lease was taken or ended, before " +
              $"its bootstrap; it stays until that bootstrap or its stand-in's life ({_link.Times.StandInLife.TotalSeconds:0} s after " +
              "its creation).");
        return false;
    }

    /// <summary>
    /// StandInLife after the creation: the bootstrap is past (it reads the plan within the lease) or never comes, so the plan, the stand-in
    /// and the copy of the launch go.
    /// </summary>
    public void StandInExpired()
    {
        bool playing;
        lock (_gate)
            playing = _retired || _finishSent || _unarmed;
        DropStandIn();
        CampaignBattleRegistry.Remove(Admission);
        if (!playing)
            Leave(LinkPveWords.Expired);
    }

    /// <summary>The longest life of a battle (its time limit and the windows around it): one never finished leaves (lost).</summary>
    public void LifeEnded()
    {
        lock (_gate)
            if (_finishSent || _unarmed)
                return;
        Leave(LinkWords.Lost);
    }

    private void DropStandIn()
    {
        IDisposable? standIn;
        lock (_gate)
        {
            standIn = _standIn;
            _standIn = null;
        }
        standIn?.Dispose();
        ArenaProtocol.ForgetMirroredLaunch(RoomId, Generation, Players);
    }

    /// <summary>
    /// The battle leaves the Battle process (once): its timers, stand-in, copy of the launch, lease and plan, then SoloClosed.
    /// </summary>
    public void Leave(string reason)
    {
        IDisposable? standIn;
        bool closeConnection;
        long connection;
        lock (_gate)
        {
            if (_closed)
                return;
            _closed = true;
            standIn = _standIn;
            _standIn = null;
            closeConnection = !_connectionClosed && _connection != 0;
            _connectionClosed = true;
            connection = _connection;
        }
        try
        {
            // The waits of the battle end now (each ends without a line); none keeps the battle and its plan alive.
            _timers.Cancel();
        }
        catch (AggregateException)
        {
            _link.Counters.CountTimerFault();
        }
        standIn?.Dispose();
        ArenaProtocol.ForgetMirroredLaunch(RoomId, Generation, Players);
        _link.Handoffs.TryRevoke(CharacterId, Generation);
        CampaignBattleRegistry.Remove(Admission);
        if (closeConnection)
            _link.CloseBattleConnection(this, connection, "the Campaign battle left the Battle process");
        _link.Forget(this);
        _link.Sends.Closed(new SoloClosedMessage(LaunchId, GameEpoch, _link.Sends.BattleEpoch, reason), _link.Times.ClosedLife);
        _link.Counters.CountClosed();
        ConsoleLog.Info($"Battle process: Campaign battle {LaunchId} left the Battle process ({reason}).");
    }
}
