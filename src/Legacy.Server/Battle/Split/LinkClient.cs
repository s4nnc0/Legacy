using System.Net.Sockets;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle.Split;

/// <summary>The town end of the link.</summary>
internal sealed class LinkClient : LinkEndpoint, IGameLinkClient
{
    private const int WriterTickMs = 100;
    private const int PingPeriodMs = 1000;
    private const int FirstBackoffMs = 200;
    private const int LongestBackoffMs = 2000;

    private readonly byte[] _challenge = new byte[LinkFrames.PrefixLength + LinkFrames.HandshakeLimit];
    private readonly byte[] _welcome = new byte[LinkFrames.PrefixLength + LinkFrames.WelcomeLimit];
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _stopped = new();
    private readonly CancellationTokenRegistration _stopRegistration;
    private readonly object _connectGate = new();
    private Socket? _connecting;
    private LinkHealth? _health;
    private long _healthAt = long.MinValue;
    private long _rttMs = -1;
    private long _attempts;

    public LinkClient(LinkSettings settings, LinkPeerInfo self, ReadOnlyMemory<byte> key, CancellationToken stop)
        : base(ServerRole.Game, settings, self, key)
    {
        Retire = new LinkWorkQueue<Action>("battle-link retire", 4096, static action => action(), TimeSpan.FromSeconds(1),
            () => RetireTick?.Invoke());
        Results = new LinkWorkQueue<Action>("link-results", 256, static action => action());
        _thread = new Thread(Run) { IsBackground = true, Name = "battle-link writer" };
        _thread.Start();
        _stopRegistration = stop.Register(() => _ = DisposeAsync());
    }

    /// <summary>The retire thread: the work a reader must not do (a lock of the Game registry, the cancel callbacks).</summary>
    internal LinkWorkQueue<Action> Retire { get; }

    /// <summary>The results thread: the storage work of a finished battle (Submit, the journal's fsync).</summary>
    internal LinkWorkQueue<Action> Results { get; }

    /// <summary>Once a second on the retire thread (the town's 0xB cap of launched members).</summary>
    internal Action? RetireTick { get; set; }

    /// <summary>
    /// After every Welcome, on the writer thread before the session's first frame: the Battle epoch and the battles alive there (the town's
    /// reconcile).
    /// </summary>
    internal Action<Guid, IReadOnlyList<LiveEntry>>? Welcomed { get; set; }

    public LinkMode Mode => Session?.Mode ?? LinkMode.Down;

    public string? ModeReason => Session is { } session ? session.Reason : "no link";

    public LinkHealth? LastHealth => Volatile.Read(ref _health);

    public long HealthAgeMs
    {
        get
        {
            var at = Volatile.Read(ref _healthAt);
            return at == long.MinValue ? long.MaxValue : Environment.TickCount64 - at;
        }
    }

    /// <summary>The round trip of the last Ping, in ms (-1 before the first Pong).</summary>
    public long RoundTripMs => Interlocked.Read(ref _rttMs);

    /// <summary>Connection attempts so far.</summary>
    public long Attempts => Interlocked.Read(ref _attempts);

    /// <summary>The battle epoch of the live link (empty without one).</summary>
    public Guid BattleEpoch => Session?.PeerEpoch ?? Guid.Empty;

    /// <summary>The link thread: a failure of the loop itself is an ERROR and the loop starts again a second later.</summary>
    private void Run()
    {
        while (!Stopping)
        {
            try
            {
                ConnectUntilStopped();
            }
            catch (Exception exception)
            {
                try
                {
                    ConsoleLog.Error($"Battle link (town): the link loop failed ({LinkLines.Describe(exception)}); battles start " +
                        "in the town, connecting again in 1 s.");
                }
                catch (Exception)
                {
                }
                _stopped.Wait(1000);
            }
        }
    }

    private void ConnectUntilStopped()
    {
        var backoff = FirstBackoffMs;
        while (!Stopping)
        {
            LinkSession? session = null;
            try
            {
                Interlocked.Increment(ref _attempts);
                session = Connect();
            }
            catch (Exception exception) when (!Stopping)
            {
                Counters.CountHandshakeFailure();
                SlowLines.Warn("connect", $"Battle link: no link to {Settings.Endpoint} ({LinkLines.Describe(exception)}); " +
                    "battles start in the town until it is up.");
            }
            catch (Exception) when (Stopping)
            {
                return;
            }
            if (session is null)
            {
                _stopped.Wait(backoff);
                backoff = Math.Min(backoff * 2, LongestBackoffMs);
                continue;
            }
            backoff = FirstBackoffMs;
            RunWriter(session);
            session.Close(Stopping ? "the town stops" : "the writer ended");
            AwaitReader(session);
            if (!Stopping)
                _stopped.Wait(FirstBackoffMs);
        }
    }

    private void AwaitReader(LinkSession session)
    {
        if (session.JoinReader(TimeSpan.FromSeconds(2)))
            return;
        Counters.CountFenced();
        ConsoleLog.Error($"Battle link (town): the reader of gen {session.Gen} did not end in 2 s; no new link is made until it ends " +
            "(battles start in the town).");
        while (!Stopping && !session.JoinReader(TimeSpan.FromMilliseconds(500)))
        {
        }
        if (!Stopping)
            ConsoleLog.Info($"Battle link (town): the reader of gen {session.Gen} ended; connecting again.");
    }

    /// <summary>One connection and its handshake; null when the peer refused or did not prove the key.</summary>
    private LinkSession? Connect()
    {
        var endpoint = Settings.Endpoint;
        var socket = new Socket(endpoint.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        lock (_connectGate)
        {
            if (Stopping)
            {
                socket.Dispose();
                return null;
            }
            _connecting = socket;
        }
        try
        {
            socket.Connect(endpoint);
            socket.SendTimeout = (int)LinkFrames.HandshakeDeadline.TotalMilliseconds;
            var deadline = (long)LinkFrames.HandshakeDeadline.TotalMilliseconds;
            var frame = LinkFrames.ReadBounded(socket, _challenge, Environment.TickCount64 + deadline);
            if (frame.Type == LinkType.HandshakeRefused)
                return Refused(socket, frame);
            if (frame.Type != LinkType.Challenge)
                throw new LinkFrameException($"the first frame is {LinkLines.Name(frame.Type)}, not Challenge");
            var challenge = LinkFrames.Parse(frame, LinkJsonContext.Default.ChallengeMessage);
            if (challenge.Nonce is not { Length: LinkHandshake.NonceLength })
                throw new LinkFrameException("the Challenge nonce is not 32 bytes");

            var nonce = LinkHandshake.Nonce();
            var mine = LinkHandshake.Compact(Self.FingerprintParts);
            var hello = new HelloMessage(LinkHandshake.Mac(Key, 'G', challenge.Nonce), nonce, Self.Epoch, Self.StorageIdentity,
                Self.Mvid, Self.Major, Self.Minor, Self.SchemaHash, Self.Fingerprint, mine);
            var bytes = LinkFrames.Encode(LinkType.Hello, hello, LinkJsonContext.Default.HelloMessage);
            if (bytes.Length - LinkFrames.PrefixLength > LinkFrames.HelloLimit)
            {
                SlowLines.Warn("parts", $"Battle link (town): {mine.Count} rule parts do not fit the Hello; only the full hash is sent.");
                hello = hello with { Parts = new Dictionary<string, string> { [LinkHandshake.TooManyParts] = "too many to list" } };
                bytes = LinkFrames.Encode(LinkType.Hello, hello, LinkJsonContext.Default.HelloMessage);
            }
            LinkFrames.Send(socket, bytes);

            frame = LinkFrames.ReadBounded(socket, _welcome, Environment.TickCount64 + (long)LinkFrames.WelcomeDeadline.TotalMilliseconds);
            if (frame.Type == LinkType.HandshakeRefused)
                return Refused(socket, frame);
            if (frame.Type != LinkType.Welcome)
                throw new LinkFrameException($"the answer to Hello is {LinkLines.Name(frame.Type)}, not Welcome");
            var welcome = LinkFrames.Parse(frame, LinkJsonContext.Default.WelcomeMessage);
            if (!LinkHandshake.Verify(Key, 'B', nonce, welcome.Mac))
            {
                Counters.CountAuthFailure();
                SlowLines.Error("auth", $"Battle link (town): the process on {endpoint} did not prove the key; nothing more is sent to it.");
                Discard(socket);
                return null;
            }
            if (welcome.LinkGen != challenge.LinkGen)
                throw new LinkFrameException($"Welcome names gen {welcome.LinkGen}, the Challenge {challenge.LinkGen}");

            var (own, ownReason) = LinkHandshake.Decide(Self.Major, Self.Minor, Self.SchemaHash, Self.Fingerprint, mine,
                challenge.Major, challenge.Minor, challenge.SchemaHash, welcome.Fingerprint, welcome.Parts);
            var mode = welcome.Mode is LinkMode.Place or LinkMode.SettleOnly or LinkMode.Refuse
                ? LinkHandshake.Stricter(welcome.Mode, own) : LinkMode.Refuse;
            var reason = mode == own ? ownReason : welcome.Reason ?? ownReason;

            lock (_connectGate)
                _connecting = null;
            Fence(challenge.LinkGen);
            var session = new LinkSession(socket, challenge.LinkGen, mode, reason, welcome.BattleEpoch, welcome.Mvid, null);
            Install(session);
            StartReader(session);
            Outbox.MakeAllDue();
            Announce(session, welcome);
            Reconcile(session, welcome);
            return session;
        }
        catch
        {
            lock (_connectGate)
                _connecting = null;
            Discard(socket);
            throw;
        }
    }

    private LinkSession? Refused(Socket socket, LinkFrame frame)
    {
        var reason = "(no reason)";
        try
        {
            reason = LinkFrames.Parse(frame, LinkJsonContext.Default.HandshakeRefusedMessage).Reason ?? reason;
        }
        catch (Exception exception) when (exception is System.Text.Json.JsonException or LinkFrameException)
        {
        }
        Counters.CountHandshakeFailure();
        SlowLines.Error("refused", $"Battle link (town): the Battle process refused the link: {Clip(reason)}.");
        lock (_connectGate)
            _connecting = null;
        Discard(socket);
        return null;
    }

    private void Announce(LinkSession session, WelcomeMessage welcome)
    {
        var line = $"Battle link up: gen {session.Gen}, mode {session.Mode}, Battle epoch {welcome.BattleEpoch:D}, " +
            $"{welcome.Live?.Length ?? 0} live battle(s) there, {Outbox.Count} message(s) waiting.";
        switch (session.Mode)
        {
            case LinkMode.Place:
                ConsoleLog.Info(line);
                break;
            case LinkMode.SettleOnly:
                ConsoleLog.Error($"{line} New battles start in the town: {Clip(session.Reason)}.");
                break;
            default:
                ConsoleLog.Error($"{line} Nothing of a battle crosses this link: {Clip(session.Reason)}.");
                break;
        }
        if (welcome.Mvid != Self.Mvid)
            ConsoleLog.Warning($"Battle link (town): the Battle process runs another build (MVID {welcome.Mvid:D}, here {Self.Mvid:D}) with the same contract.");
    }

    private void Reconcile(LinkSession session, WelcomeMessage welcome)
    {
        if (Welcomed is not { } welcomed)
            return;
        try
        {
            welcomed(welcome.BattleEpoch, welcome.Live ?? []);
        }
        catch (Exception exception)
        {
            Counters.CountFault();
            Lines.Warn("reconcile", $"Battle link (town): the reconcile after the Welcome of gen {session.Gen} failed " +
                $"({LinkLines.Describe(exception)}); the link stays up.");
        }
    }

    private void RunWriter(LinkSession session)
    {
        var expired = new List<LinkOutboxEntry>();
        var lastPing = Environment.TickCount64 - PingPeriodMs;
        try
        {
            while (session.IsOpen && !Stopping)
            {
                var now = Environment.TickCount64;
                if (now - lastPing >= PingPeriodMs)
                {
                    session.Write(LinkFrames.Encode(LinkType.Ping, new PingMessage(now), LinkJsonContext.Default.PingMessage));
                    lastPing = now;
                }
                WriteQueued(session, 512);
                if (session.Mode != LinkMode.Refuse)
                    WriteDue(session, expired);
                session.Wait((int)Math.Clamp(lastPing + PingPeriodMs - Environment.TickCount64, 1, WriterTickMs));
            }
        }
        catch (Exception exception) when (exception is IOException or SocketException or ObjectDisposedException)
        {
            Lost(session, exception);
        }
        catch (Exception exception)
        {
            ConsoleLog.Error($"Battle link (town): the writer of gen {session.Gen} ended on {LinkLines.Describe(exception)}.");
            Lost(session, exception);
        }
    }

    private protected override bool BuiltIn(LinkSession session, LinkFrame frame)
    {
        switch (frame.Type)
        {
            case LinkType.Pong:
                var pong = LinkFrames.Parse(frame, LinkJsonContext.Default.PongMessage);
                Interlocked.Exchange(ref _rttMs, Math.Max(0, Environment.TickCount64 - pong.Echo));
                Heard(pong.Health);
                return true;
            case LinkType.Status:
                Heard(LinkFrames.Parse(frame, LinkJsonContext.Default.StatusMessage).Health);
                return true;
            case LinkType.Ack:
                var ack = LinkFrames.Parse(frame, LinkJsonContext.Default.AckMessage);
                if (ack.Key is not null)
                    Confirm(ack.Of, ack.Key, LinkConfirm.Ack);
                return true;
            case LinkType.RetireSource:
                var retire = LinkFrames.Parse(frame, LinkJsonContext.Default.RetireSourceMessage);
                if (retire.GameEpoch != Self.Epoch)
                {
                    AnswerRetire(session, retire, true, "epochGone");
                    return true;
                }
                if (HasRoute(LinkType.RetireSource))
                    return false;
                Lines.Warn("retire-unrouted", $"Battle link (town): a RetireSource of this town has no handler; answered as an error.");
                AnswerRetire(session, retire, false, "error");
                return true;
            case LinkType.Challenge or LinkType.Hello or LinkType.Welcome or LinkType.HandshakeRefused or LinkType.Ping:
                Counters.CountProtocol();
                Lines.Warn("protocol", $"Battle link (town): {LinkLines.Frame(frame.Type, frame.Seq, frame.Length)} on a live link; dropped.");
                return true;
            default:
                return false;
        }
    }

    /// <summary>A RetireSource handler that threw: answered as not retired (error), so the Battle process stops asking.</summary>
    private protected override void DefaultFault(LinkInbound inbound, Exception exception)
    {
        if (inbound.Type != LinkType.RetireSource)
            return;
        var retire = inbound.Read(LinkJsonContext.Default.RetireSourceMessage);
        inbound.Reply(LinkType.Retired, new RetiredMessage(retire.GameEpoch, retire.SourceConnectionId, retire.Generation, false, "error"),
            LinkJsonContext.Default.RetiredMessage);
    }

    private static void AnswerRetire(LinkSession session, RetireSourceMessage retire, bool done, string reason)
    {
        LinkMetrics.CountDomainSend();
        session.TryWrite(LinkFrames.Encode(LinkType.Retired,
            new RetiredMessage(retire.GameEpoch, retire.SourceConnectionId, retire.Generation, done, reason),
            LinkJsonContext.Default.RetiredMessage), control: false);
    }

    /// <summary>On the reader: keeps the health of the last Pong or Status.</summary>
    private void Heard(LinkHealth? health)
    {
        if (health is null)
            return;
        var previous = Interlocked.Exchange(ref _health, health);
        Volatile.Write(ref _healthAt, Environment.TickCount64);
        var takes = Takes(health);
        if (takes == (previous is null || Takes(previous)))
            return;
        var state = $"accepting {health.Accepting}, wedged {health.Wedged}, outbox {health.Outbox}, spill {health.Spill}, " +
            $"pool wait {health.PoolProbeAgeMs} ms";
        if (!takes)
            Lines.Warn("accepting", $"Battle link (town): the Battle process takes no new battle ({state}); new battles start in the town.");
        else if (Lines.For("accepting again").Admit($"Battle link (town): the Battle process takes new battles again ({state}).") is { } line)
            ConsoleLog.Info(line);
    }

    private static bool Takes(LinkHealth health) => health.Accepting && !health.Wedged;

    private static string Clip(string? text) =>
        text is null ? "(none)" : text.Length <= 200 ? text : text[..200] + "…";

    private static void Discard(Socket socket)
    {
        try
        {
            socket.Shutdown(SocketShutdown.Both);
        }
        catch (Exception exception) when (exception is SocketException or ObjectDisposedException)
        {
        }
        socket.Dispose();
    }

    private protected override void Stop()
    {
        _stopRegistration.Dispose();
        _stopped.Set();
        lock (_connectGate)
        {
            _connecting?.Dispose();
            _connecting = null;
        }
        var session = Installed;
        session?.Close("the town stops");
        _thread.Join(TimeSpan.FromSeconds(2));
        session?.JoinReader(TimeSpan.FromSeconds(2));
        Retire.Stop(TimeSpan.FromSeconds(2));
        Results.Stop(TimeSpan.FromSeconds(2));
    }
}
