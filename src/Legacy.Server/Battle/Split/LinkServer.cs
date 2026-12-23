using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Legacy.Server.Diagnostics;
using Legacy.Server.Transport;

namespace Legacy.Server.Battle.Split;

/// <summary>The Battle end of the link.</summary>
internal sealed class LinkServer : LinkEndpoint, IBattleLinkServer
{
    /// <summary>The wait of the writer between two looks at the outbox and the health.</summary>
    private const int WriterTickMs = 100;

    private const int StatusPeriodMs = 5000;

    /// <summary>The wait for the reader of a replaced link before the new link is refused.</summary>
    internal static TimeSpan FenceJoinLimit { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>The age at which an unconfirmed result is written to the spill.</summary>
    internal static TimeSpan SpillAfter { get; set; } = TimeSpan.FromSeconds(5);

    private readonly IBattleHealthSource _health;
    private readonly Func<IReadOnlyList<LiveEntry>> _live;
    private readonly LinkSpill _spill;
    private readonly byte[] _handshake = new byte[LinkFrames.PrefixLength + LinkFrames.HelloLimit];
    private readonly Thread _accept;
    private readonly CancellationTokenRegistration _stopRegistration;
    private readonly object _listenerGate = new();

    /// <summary>
    /// The results confirmed whose "done" line is queued and not written yet: the spill still lists them, and they are never read back from
    /// it in the meantime.
    /// </summary>
    private readonly ConcurrentDictionary<(LinkType Type, string Key), byte> _doneQueued = new();

    private Socket? _listener;
    private long _nextGen;
    private LinkSession? _fenced;
    private volatile bool _ready;

    // Owned by the spill thread.
    private bool _spillFull;

    public LinkServer(LinkSettings settings, LinkPeerInfo self, ReadOnlyMemory<byte> key, IBattleHealthSource health,
        Func<IReadOnlyList<LiveEntry>> live, CancellationToken stop)
        : base(ServerRole.Battle, settings, self, key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(settings.SpillDirectory);
        _health = health;
        _live = live;
        _spill = new LinkSpill(settings.SpillDirectory, settings.SpillMaxAge, settings.SpillLimit, settings.SpillBytes, SpillTick);
        Socket listener;
        try
        {
            // The files on disk are read before the first line names their count (10 s at most).
            _spill.Flush(TimeSpan.FromSeconds(10));
            listener = Listen(settings.Endpoint);
        }
        catch
        {
            _spill.Dispose();
            throw;
        }
        _listener = listener;
        Port = ((IPEndPoint)listener.LocalEndPoint!).Port;
        _accept = new Thread(AcceptLoop) { IsBackground = true, Name = "battle-link accept" };
        _ready = true;
        _accept.Start();
        _stopRegistration = stop.Register(() => _ = DisposeAsync());
        ConsoleLog.Info($"Battle link listening on {settings.Endpoint.Address}:{Port} (contract {self.Major}.{self.Minor}, " +
            $"schema {LinkHandshake.Short(self.SchemaHash)}, spill {settings.SpillDirectory}).");
    }

    public int Port { get; }

    public bool Connected => Session is not null;

    public int OutboxDepth => Outbox.Count;

    public int SpillDepth => _spill.Pending;

    internal LinkSpill Spill => _spill;

    /// <summary>The health sent in every Pong and Status: the source's, with the link's own outbox, spill and pressure.</summary>
    internal LinkHealth Health()
    {
        LinkHealth? source = null;
        try
        {
            source = _health.Snapshot();
        }
        catch (Exception exception)
        {
            Lines.Warn("health", $"Battle link: the health snapshot failed ({LinkLines.Describe(exception)}); sent as not accepting.");
        }
        source ??= new LinkHealth(long.MaxValue, 0, false, true, 0, 0, 0, 0, 0, 0, Environment.TickCount64);
        var pressure = Outbox.HalfFull || _spill.Full;
        return source with { Outbox = Outbox.Count, Spill = _spill.Pending, Accepting = source.Accepting && !pressure };
    }

    /// <summary>At least once, a result of a battle.</summary>
    internal LinkEnqueue TryEnqueueResult<T>(LinkType type, string key, T message, T replay,
        System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info, LinkConfirm required, Guid? storageIdentity)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        LinkMetrics.CountDomainSend();
        var entry = new LinkOutboxEntry
        {
            Type = type,
            Key = key,
            Payload = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(message, info),
            ReplayPayload = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(replay, info),
            IsResult = true,
            StorageIdentity = storageIdentity,
            Required = required,
            CreatedAt = Environment.TickCount64,
            AtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
        };
        var added = Outbox.TryAdd(entry);
        if (added == LinkEnqueue.Dropped)
            added = Outbox.TryAdd(entry, beyondLimit: true);
        if (added == LinkEnqueue.Duplicate)
            return added;
        if (added == LinkEnqueue.Overflow)
        {
            Counters.CountOverflow();
            Lines.Error("result-overflow", $"Battle link: the outbox is full; the result {LinkLines.Name(type)} {key} is kept " +
                "in memory above the limit and written to the spill.");
            GiveToSpill(entry);
            Session?.Signal();
            return LinkEnqueue.Overflow;
        }
        if (Session is not { Mode: not LinkMode.Refuse } session || Outbox.HalfFull)
            GiveToSpill(entry);
        else
            session.Signal();
        return added;
    }

    public async Task<bool> DrainAsync(TimeSpan limit)
    {
        var until = Environment.TickCount64 + (long)limit.TotalMilliseconds;
        while (Outbox.Count > 0 || _spill.Pending > 0)
        {
            if (Environment.TickCount64 >= until)
                return false;
            await Task.Delay(50).ConfigureAwait(false);
        }
        return true;
    }

    private void GiveToSpill(LinkOutboxEntry entry)
    {
        if (!Outbox.MarkSpill(entry))
            return;
        if (!_spill.Queue.TryWrite(() => WriteToSpill(entry)))
            Outbox.UnmarkSpill(entry);
    }

    /// <summary>On the spill thread.</summary>
    private void WriteToSpill(LinkOutboxEntry entry)
    {
        if (!Outbox.Holds(entry))
            return;
        try
        {
            _spill.AppendNow(entry);
            Counters.CountSpilled();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Lines.Error("spill-write", $"Battle spill: {LinkLines.Name(entry.Type)} {entry.Key} could not be written " +
                $"({LinkLines.Describe(exception)}); it stays in memory and is written again later.");
            Outbox.UnmarkSpill(entry);
        }
    }

    private protected override void OnRemoved(LinkOutboxEntry entry)
    {
        if (!entry.IsResult || !entry.SpillQueued)
            return;
        var key = (entry.Type, entry.Key);
        _doneQueued[key] = 0;
        if (_spill.TryDone(entry, () => _doneQueued.TryRemove(key, out _)))
            return;
        _doneQueued.TryRemove(key, out _);
        Lines.Error("spill-done", $"Battle link: the spill queue is full; the end of {LinkLines.Name(entry.Type)} {entry.Key} " +
            "is not written, so it is sent once more after a restart (the town ignores it by its key).");
    }

    /// <summary>Whether a result on disk is known here: waiting in the outbox, or confirmed with its end not written yet.</summary>
    private bool Known(LinkType type, string key) => Outbox.Contains(type, key) || _doneQueued.ContainsKey((type, key));

    /// <summary>
    /// Every second on the spill thread: unconfirmed results past 5 s (all of them when the outbox is half full) are written.
    /// </summary>
    private void SpillTick()
    {
        if (!_ready)
            return;
        foreach (var entry in Outbox.TakeUnspilledResults(Outbox.HalfFull ? 0 : (long)SpillAfter.TotalMilliseconds))
            WriteToSpill(entry);
        var full = _spill.Full;
        if (full != _spillFull)
        {
            _spillFull = full;
            if (full)
                ConsoleLog.Error($"Battle spill: full ({_spill.Pending} result(s), {_spill.PendingBytes} B in {_spill.Directory}); " +
                    "the Battle process takes no new match until the town confirms them.");
            else
                ConsoleLog.Info($"Battle spill: below its limits again ({_spill.Pending} result(s)); new matches are taken.");
        }
        if (Session is { Mode: not LinkMode.Refuse } session && !Outbox.HalfFull &&
            _spill.HasPendingBeyond(session.PeerStorage, Known))
            Replay(session);
    }

    /// <summary>On the spill thread: the results on disk for this town's storage go back to the outbox.</summary>
    private void Replay(LinkSession session)
    {
        var count = _spill.ReplayNow(session.PeerStorage, Known, record =>
        {
            var entry = new LinkOutboxEntry
            {
                Type = record.Type,
                Key = record.Key!,
                Payload = record.Payload!,
                IsResult = true,
                StorageIdentity = record.StorageIdentity,
                Required = record.Required == LinkConfirm.None ? LinkConfirm.Ack : record.Required,
                CreatedAt = Environment.TickCount64,
                AtUnixMs = record.AtUnixMs,
                FromSpill = true,
                SpillQueued = true,
            };
            return Outbox.TryAdd(entry) is LinkEnqueue.Queued or LinkEnqueue.Duplicate;
        });
        if (count > 0)
        {
            ConsoleLog.Info($"Battle link: {count} result(s) read back from the spill for storage " +
                $"{LinkSpill.FileId(session.PeerStorage)} (sent without arming).");
            session.Signal();
        }
    }

    private void AfterWelcome(LinkSession session)
    {
        foreach (var (storage, count) in _spill.Others(session.PeerStorage))
            ConsoleLog.Error($"Battle link: {count} result(s) on disk belong to storage {storage}, not to this town's storage " +
                $"{LinkSpill.FileId(session.PeerStorage)}; they are kept and never sent to it.");
        if (session.Mode != LinkMode.Refuse)
            Replay(session);
    }

    private static Socket Listen(IPEndPoint endpoint)
    {
        var listener = new Socket(endpoint.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            if (OperatingSystem.IsWindows())
                listener.ExclusiveAddressUse = true;
            listener.Bind(endpoint);
            listener.Listen(16);
            return listener;
        }
        catch
        {
            listener.Dispose();
            throw;
        }
    }

    /// <summary>The accept thread: a failure of the loop itself is an ERROR and the loop starts again a second later.</summary>
    private void AcceptLoop()
    {
        while (!Stopping)
        {
            try
            {
                AcceptUntilStopped();
            }
            catch (Exception exception)
            {
                try
                {
                    ConsoleLog.Error($"Battle link: the accept loop failed ({LinkLines.Describe(exception)}); accepting again in 1 s.");
                }
                catch (Exception)
                {
                }
                Thread.Sleep(1000);
            }
        }
    }

    private void AcceptUntilStopped()
    {
        var wait = TimeSpan.Zero;
        while (!Stopping)
        {
            Socket socket;
            try
            {
                socket = (_listener ?? throw new ObjectDisposedException("listener")).Accept();
                wait = TimeSpan.Zero;
            }
            catch (Exception exception) when (!Stopping && AcceptErrors.IsTransient(exception))
            {
                wait = AcceptErrors.NextWait(wait, exception);
                Lines.Warn("accept", $"Battle link accept failed ({LinkLines.Describe(exception)}); accepting again in " +
                    $"{wait.TotalMilliseconds:0} ms.");
                Thread.Sleep(wait);
                continue;
            }
            catch (Exception exception) when (!Stopping)
            {
                ConsoleLog.Error($"Battle link stopped accepting ({LinkLines.Describe(exception)}); listening again.");
                Relisten();
                continue;
            }
            catch
            {
                return;
            }
            try
            {
                Serve(socket);
            }
            catch (Exception exception)
            {
                Counters.CountHandshakeFailure();
                SlowLines.Warn("handshake", $"Battle link: a connection failed in the handshake ({LinkLines.Describe(exception)}).");
                Discard(socket);
            }
        }
    }

    /// <summary>A new listener on the same port, again after 1 s doubling to 5 s while the port is taken.</summary>
    private void Relisten()
    {
        var delay = 1000;
        while (true)
        {
            SocketException? failure = null;
            lock (_listenerGate)
            {
                if (Stopping)
                    return;
                _listener?.Dispose();
                _listener = null;
                try
                {
                    _listener = Listen(new IPEndPoint(Settings.Endpoint.Address, Port));
                }
                catch (SocketException exception)
                {
                    failure = exception;
                }
            }
            if (failure is null)
            {
                ConsoleLog.Info($"Battle link listening again on {Settings.Endpoint.Address}:{Port}.");
                return;
            }
            SlowLines.Error("listen", $"Battle link cannot listen on {Port} ({LinkLines.Describe(failure)}); trying again.");
            Thread.Sleep(delay);
            delay = Math.Min(delay * 2, 5000);
        }
    }

    /// <summary>The handshake of one connection on the accept thread; a failure throws (the connection is discarded).</summary>
    private void Serve(Socket socket)
    {
        socket.NoDelay = true;
        socket.SendTimeout = (int)LinkFrames.HandshakeDeadline.TotalMilliseconds;
        if (_fenced is { } fenced)
        {
            if (fenced.ReaderAlive)
            {
                Counters.CountFenced();
                SlowLines.Error("fenced", $"Battle link: the reader of gen {fenced.Gen} has still not ended; the new connection is refused.");
                Discard(socket);
                return;
            }
            _fenced = null;
        }
        var gen = Interlocked.Increment(ref _nextGen);
        var nonce = LinkHandshake.Nonce();
        LinkFrames.Send(socket, LinkFrames.Encode(LinkType.Challenge,
            new ChallengeMessage(nonce, Self.Epoch, Self.Major, Self.Minor, Self.SchemaHash, gen), LinkJsonContext.Default.ChallengeMessage));
        var frame = LinkFrames.ReadBounded(socket, _handshake,
            Environment.TickCount64 + (long)LinkFrames.HandshakeDeadline.TotalMilliseconds);
        if (frame.Type != LinkType.Hello)
        {
            Refuse(socket, "the first frame is not Hello");
            return;
        }
        var hello = LinkFrames.Parse(frame, LinkJsonContext.Default.HelloMessage);
        if (hello.Nonce is not { Length: LinkHandshake.NonceLength } || !LinkHandshake.Verify(Key, 'G', nonce, hello.Mac))
        {
            Counters.CountAuthFailure();
            SlowLines.Error("auth", $"Battle link: a connection on port {Port} did not prove the key; refused (nothing of a battle was sent to it).");
            Refuse(socket, "authentication");
            return;
        }
        var mine = LinkHandshake.Compact(Self.FingerprintParts);
        var (mode, reason) = LinkHandshake.Decide(Self.Major, Self.Minor, Self.SchemaHash, Self.Fingerprint, mine,
            hello.Major, hello.Minor, hello.SchemaHash, hello.Fingerprint, hello.Parts);
        if (Stopping)
        {
            Refuse(socket, "the Battle process stops");
            return;
        }

        // The fence: the old reader drops what it reads from now on, and it ends before the new link's first frame.
        Fence(gen);
        if (Installed is { } old)
        {
            if (old.Close("replaced by a new link"))
                Counters.CountDown();
            var limit = FenceJoinLimit;
            if (!old.JoinReader(limit))
            {
                _fenced = old;
                Counters.CountFenced();
                ConsoleLog.Error($"Battle link: the reader of gen {old.Gen} did not end in {limit.TotalSeconds:0.#} s; the new link " +
                    $"(gen {gen}) is refused and no other is taken until it ends.");
                Discard(socket);
                return;
            }
            old.JoinWriter(TimeSpan.FromSeconds(2));
        }

        IReadOnlyList<LiveEntry> live;
        try
        {
            live = _live() ?? [];
        }
        catch (Exception exception)
        {
            live = [];
            ConsoleLog.Warning($"Battle link: the list of live battles failed ({LinkLines.Describe(exception)}); Welcome lists none.");
        }
        var welcome = new WelcomeMessage(LinkHandshake.Mac(Key, 'B', hello.Nonce), Self.Epoch, Self.Mvid, Self.Fingerprint, mine,
            mode, reason, [.. live], gen);
        var json = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(welcome, LinkJsonContext.Default.WelcomeMessage);
        if (LinkFrames.MinimumLength + json.Length > LinkFrames.WelcomeLimit)
        {
            // The town reads at most WelcomeLimit before the key is proved; a larger Welcome would never be read.
            SlowLines.Error("welcome-size", $"Battle link: the Welcome with {live.Count} live battle(s) is {json.Length} B, above " +
                $"{LinkFrames.WelcomeLimit} B; the link is refused until fewer battles are alive (new battles start in the town).");
            Refuse(socket, "the list of live battles does not fit the Welcome");
            return;
        }
        LinkFrames.Send(socket, LinkFrames.Encode(LinkType.Welcome, json));

        var session = new LinkSession(socket, gen, mode, reason, hello.GameEpoch, hello.Mvid, hello.StorageIdentity);
        // Every waiting message is due on the new link; before the install, so a message given after it is not sent twice.
        Outbox.MakeAllDue();
        Install(session);
        if (Stopping)
        {
            // The stop began while this link was made: it may not have seen it, so it ends here.
            session.Close("the Battle process stops");
            return;
        }
        StartReader(session);
        var writer = new Thread(() => RunWriter(session)) { IsBackground = true, Name = "battle-link writer" };
        session.Writer = writer;
        writer.Start();
        Announce(session, hello);
        _spill.Queue.TryWrite(() => AfterWelcome(session));
    }

    private void Announce(LinkSession session, HelloMessage hello)
    {
        var line = $"Battle link up: gen {session.Gen}, mode {session.Mode}, town epoch {hello.GameEpoch:D}, storage " +
            $"{LinkSpill.FileId(hello.StorageIdentity)}, {Outbox.Count} message(s) waiting, {_spill.Pending} on disk.";
        switch (session.Mode)
        {
            case LinkMode.Place:
                ConsoleLog.Info(line);
                break;
            case LinkMode.SettleOnly:
                ConsoleLog.Error($"{line} No new match is placed here: {session.Reason}.");
                break;
            default:
                ConsoleLog.Error($"{line} Nothing of a battle crosses this link: {session.Reason}.");
                break;
        }
        if (hello.Mvid != Self.Mvid)
            ConsoleLog.Warning($"Battle link: the town runs another build (MVID {hello.Mvid:D}, here {Self.Mvid:D}) with the same contract.");
    }

    private void RunWriter(LinkSession session)
    {
        var expired = new List<LinkOutboxEntry>();
        var lastStatus = Environment.TickCount64 - StatusPeriodMs;
        LinkHealth? sent = null;
        try
        {
            while (session.IsOpen && !Stopping)
            {
                session.Wait(WriterTickMs);
                if (!session.IsOpen)
                    break;
                WriteQueued(session, 512);
                if (session.Mode != LinkMode.Refuse)
                    WriteDue(session, expired);
                var now = Environment.TickCount64;
                var health = Health();
                if (now - lastStatus >= StatusPeriodMs || sent is null || sent.Accepting != health.Accepting || sent.Wedged != health.Wedged)
                {
                    session.Write(LinkFrames.Encode(LinkType.Status, new StatusMessage(health), LinkJsonContext.Default.StatusMessage));
                    lastStatus = now;
                    sent = health;
                }
            }
            // A writer that ends on the stop ends its session too: no link stays open after the stop.
            session.Close(Stopping ? "the Battle process stops" : "the writer ended");
        }
        catch (Exception exception) when (exception is IOException or SocketException or ObjectDisposedException)
        {
            Lost(session, exception);
        }
        catch (Exception exception)
        {
            ConsoleLog.Error($"Battle link: the writer of gen {session.Gen} ended on {LinkLines.Describe(exception)}.");
            Lost(session, exception);
        }
    }

    private protected override bool BuiltIn(LinkSession session, LinkFrame frame)
    {
        switch (frame.Type)
        {
            case LinkType.Ping:
                var ping = LinkFrames.Parse(frame, LinkJsonContext.Default.PingMessage);
                session.TryWrite(LinkFrames.Encode(LinkType.Pong, new PongMessage(ping.Tick, Health()),
                    LinkJsonContext.Default.PongMessage), control: true);
                return true;
            case LinkType.Ack:
                var ack = LinkFrames.Parse(frame, LinkJsonContext.Default.AckMessage);
                if (ack.Key is not null)
                    Confirm(ack.Of, ack.Key, LinkConfirm.Ack);
                return true;
            case LinkType.Retired:
                var retired = LinkFrames.Parse(frame, LinkJsonContext.Default.RetiredMessage);
                Confirm(LinkType.RetireSource, LinkKeys.Retire(retired.GameEpoch, retired.SourceConnectionId, retired.Generation),
                    LinkConfirm.Retired);
                return !HasRoute(LinkType.Retired);
            case LinkType.Challenge or LinkType.Hello or LinkType.Welcome or LinkType.HandshakeRefused or LinkType.Pong:
                Counters.CountProtocol();
                Lines.Warn("protocol", $"Battle link: {LinkLines.Frame(frame.Type, frame.Seq, frame.Length)} on a live link; dropped.");
                return true;
            default:
                return false;
        }
    }

    private static void Refuse(Socket socket, string reason)
    {
        try
        {
            LinkFrames.Send(socket, LinkFrames.Encode(LinkType.HandshakeRefused, new HandshakeRefusedMessage(reason),
                LinkJsonContext.Default.HandshakeRefusedMessage));
        }
        catch (Exception exception) when (exception is SocketException or IOException or ObjectDisposedException)
        {
        }
        Discard(socket);
    }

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
        lock (_listenerGate)
        {
            _listener?.Dispose();
            _listener = null;
        }
        Installed?.Close("the Battle process stops");
        _accept.Join(TimeSpan.FromSeconds(2));
        // A link the accept thread installed while the stop began.
        var session = Installed;
        session?.Close("the Battle process stops");
        session?.JoinReader(TimeSpan.FromSeconds(2));
        session?.JoinWriter(TimeSpan.FromSeconds(2));
        // Results the town has not confirmed and that are not on disk yet (younger than 5 s on a live link) are written before the files
        // close: a stop loses none of them.
        if (!_spill.Queue.TryWrite(() =>
            {
                foreach (var entry in Outbox.TakeUnspilledResults(0))
                    WriteToSpill(entry);
            }))
            ConsoleLog.Error($"Battle spill: the queue is full at the stop; {Outbox.Count} message(s) in memory may not be on disk.");
        _spill.Dispose();
    }
}
