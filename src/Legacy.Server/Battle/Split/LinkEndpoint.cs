using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle.Split;

/// <summary>Counts of one end of the link (read lock-free).</summary>
internal sealed class LinkCounters
{
    private long _received, _stale, _unrouted, _faults, _refusedByMode, _dropped, _authFailures, _handshakeFailures,
        _linksUp, _linksDown, _fenced, _spilled, _overflow, _protocol;

    public long Received => Interlocked.Read(ref _received);

    /// <summary>Frames read by a replaced session after the new one was authenticated, dropped.</summary>
    public long Stale => Interlocked.Read(ref _stale);

    /// <summary>Frames of a type no handler takes.</summary>
    public long Unrouted => Interlocked.Read(ref _unrouted);

    /// <summary>Handlers that threw (the link stayed up).</summary>
    public long Faults => Interlocked.Read(ref _faults);

    /// <summary>Match and Campaign frames dropped because the mode is Refuse.</summary>
    public long RefusedByMode => Interlocked.Read(ref _refusedByMode);

    /// <summary>Outbox messages dropped because the outbox was full (never a result).</summary>
    public long Dropped => Interlocked.Read(ref _dropped);

    /// <summary>Peers that did not prove the key.</summary>
    public long AuthFailures => Interlocked.Read(ref _authFailures);

    /// <summary>Handshakes that failed for any other reason (deadline, size, format, refusal).</summary>
    public long HandshakeFailures => Interlocked.Read(ref _handshakeFailures);

    public long LinksUp => Interlocked.Read(ref _linksUp);
    public long LinksDown => Interlocked.Read(ref _linksDown);

    /// <summary>Connections refused because a replaced reader had not ended.</summary>
    public long Fenced => Interlocked.Read(ref _fenced);

    /// <summary>Results given to the spill.</summary>
    public long Spilled => Interlocked.Read(ref _spilled);

    /// <summary>Results kept in memory above the outbox limit (the spill could not take them).</summary>
    public long Overflow => Interlocked.Read(ref _overflow);

    /// <summary>Frames that break the order of the protocol (a handshake frame on a live link).</summary>
    public long Protocol => Interlocked.Read(ref _protocol);

    public void CountReceived() => Interlocked.Increment(ref _received);
    public void CountStale() => Interlocked.Increment(ref _stale);
    public void CountUnrouted() => Interlocked.Increment(ref _unrouted);
    public void CountFault() => Interlocked.Increment(ref _faults);
    public void CountRefusedByMode() => Interlocked.Increment(ref _refusedByMode);
    public void CountDropped() => Interlocked.Increment(ref _dropped);
    public void CountAuthFailure() => Interlocked.Increment(ref _authFailures);
    public void CountHandshakeFailure() => Interlocked.Increment(ref _handshakeFailures);
    public void CountUp() => Interlocked.Increment(ref _linksUp);
    public void CountDown() => Interlocked.Increment(ref _linksDown);
    public void CountFenced() => Interlocked.Increment(ref _fenced);
    public void CountSpilled() => Interlocked.Increment(ref _spilled);
    public void CountOverflow() => Interlocked.Increment(ref _overflow);
    public void CountProtocol() => Interlocked.Increment(ref _protocol);
}

/// <summary>The handler of one frame type and its answer when it throws.</summary>
internal sealed record LinkRoute(Action<LinkInbound> Handle, Action<LinkInbound, Exception>? Fault);

/// <summary>Process-wide counts of the link.</summary>
internal static class LinkMetrics
{
    private static long _domainSends;

    public static void CountDomainSend() => Interlocked.Increment(ref _domainSends);
}

/// <summary>One frame handed to a handler: its JSON, its session and the ways to answer it.</summary>
public sealed class LinkInbound
{
    private readonly LinkEndpoint _endpoint;
    private readonly LinkSession _session;
    private readonly LinkFrame _frame;

    internal LinkInbound(LinkEndpoint endpoint, LinkSession session, LinkFrame frame)
    {
        _endpoint = endpoint;
        _session = session;
        _frame = frame;
    }

    public LinkType Type => _frame.Type;
    public ulong Seq => _frame.Seq;
    public int Length => _frame.Length;
    public long LinkGen => _session.Gen;
    public Guid PeerEpoch => _session.PeerEpoch;
    public Guid? PeerStorageIdentity => _session.PeerStorage;
    public ReadOnlyMemory<byte> Json => _frame.Json;

    /// <summary>The message; a JSON error throws (the handler's fault answer runs, the link stays up).</summary>
    public T Read<T>(JsonTypeInfo<T> info) where T : class => LinkFrames.Parse(_frame, info);

    /// <summary>An answer on the session the frame came from (dropped if that session ended).</summary>
    public bool Reply<T>(LinkType type, T message, JsonTypeInfo<T> info)
    {
        LinkMetrics.CountDomainSend();
        return _session.TryWrite(LinkFrames.Encode(type, message, info), control: false);
    }

    /// <summary>The receipt of an outbox message that needs only an acknowledgement.</summary>
    public bool Ack(string key) =>
        _session.TryWrite(LinkFrames.Encode(LinkType.Ack, new AckMessage(Type, key), LinkJsonContext.Default.AckMessage), control: true);

    public bool Confirm(LinkType of, string key, LinkConfirm part) => _endpoint.Confirm(of, key, part);
}

public abstract class LinkEndpoint : IAsyncDisposable
{
    private readonly LinkRoute?[] _routes = new LinkRoute?[256];

    private LinkSession? _session;
    private long _currentGen;
    private int _stopped;

    internal LinkEndpoint(ServerRole role, LinkSettings settings, LinkPeerInfo self, ReadOnlyMemory<byte> key)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(self);
        if (key.Length != LinkKey.Length)
            throw new ArgumentOutOfRangeException(nameof(key), $"the link key is {LinkKey.Length} bytes");
        Role = role;
        Settings = settings;
        Self = self;
        Key = key.ToArray();
        Outbox = new LinkOutbox(settings.OutboxLimit, settings.OutboxBytes, settings.ResendMs, settings.ResendMaxMs,
            static () => Environment.TickCount64);
    }

    public ServerRole Role { get; }
    internal LinkSettings Settings { get; }
    internal LinkPeerInfo Self { get; }
    private protected byte[] Key { get; }
    internal LinkOutbox Outbox { get; }
    internal LinkCounters Counters { get; } = new();
    internal LinkLineBudgets Lines { get; } = new(TimeSpan.FromSeconds(1));

    /// <summary>The lines of what repeats with every attempt to connect (a Battle process down, a wrong key): one a minute.</summary>
    internal LinkLineBudgets SlowLines { get; } = new(TimeSpan.FromMinutes(1));

    internal LinkSession? Session => Volatile.Read(ref _session) is { IsOpen: true } session ? session : null;

    internal long CurrentGen => Volatile.Read(ref _currentGen);

    public long LinkGen => Session?.Gen ?? 0;

    protected bool Stopping => Volatile.Read(ref _stopped) != 0;

    private protected string Side => Role == ServerRole.Battle ? "Battle link" : "Battle link (town)";

    /// <summary>The handler of one type (set again: replaced).</summary>
    internal void Route(LinkType type, Action<LinkInbound> handle, Action<LinkInbound, Exception>? fault = null)
    {
        ArgumentNullException.ThrowIfNull(handle);
        Volatile.Write(ref _routes[(byte)type], new LinkRoute(handle, fault));
    }

    internal bool HasRoute(LinkType type) => Volatile.Read(ref _routes[(byte)type]) is not null;

    internal bool TrySend<T>(LinkType type, T message, JsonTypeInfo<T> info)
    {
        LinkMetrics.CountDomainSend();
        return Session is { } session && session.TryWrite(LinkFrames.Encode(type, message, info), control: false);
    }

    /// <summary>
    /// At least once: kept until <paramref name="required"/> arrives, sent now on a live link and again after every resend period and every
    /// new link.
    /// </summary>
    internal LinkEnqueue TryEnqueue<T>(LinkType type, string key, T message, JsonTypeInfo<T> info,
        LinkConfirm required = LinkConfirm.Ack, TimeSpan? lifetime = null)
    {
        if (type is LinkType.CreateMatch or LinkType.CreateSolo)
            throw new ArgumentException($"{type} is sent at most once and never kept in the outbox", nameof(type));
        ArgumentException.ThrowIfNullOrEmpty(key);
        LinkMetrics.CountDomainSend();
        var now = Environment.TickCount64;
        var entry = new LinkOutboxEntry
        {
            Type = type,
            Key = key,
            Payload = JsonSerializer.SerializeToUtf8Bytes(message, info),
            Required = required,
            CreatedAt = now,
            AtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            ExpiresAt = lifetime is { } life ? now + (long)life.TotalMilliseconds : long.MaxValue,
        };
        var result = Outbox.TryAdd(entry);
        if (result == LinkEnqueue.Dropped)
        {
            Counters.CountDropped();
            Lines.Error("outbox-full", $"{Side}: the outbox is full ({Outbox.Count} messages, {Outbox.Bytes} B); " +
                $"{LinkLines.Name(type)} {key} is dropped.");
        }
        else if (result == LinkEnqueue.Queued)
            Session?.Signal();
        return result;
    }

    /// <summary>One confirmation of an outbox message; true when that completed it (it left the outbox).</summary>
    internal bool Confirm(LinkType of, string key, LinkConfirm part)
    {
        if (Outbox.Confirm(of, key, part) is not { } entry)
            return false;
        OnRemoved(entry);
        return true;
    }

    /// <summary>The peer refused the message for good: it leaves the outbox (and the spill) whatever it waited for.</summary>
    internal bool Settle(LinkType of, string key)
    {
        if (Outbox.Remove(of, key) is not { } entry)
            return false;
        OnRemoved(entry);
        return true;
    }

    private protected virtual void OnRemoved(LinkOutboxEntry entry)
    {
    }

    /// <summary>The link's own frames (heartbeat, receipts); true when nothing else takes the frame.</summary>
    private protected abstract bool BuiltIn(LinkSession session, LinkFrame frame);

    /// <summary>The answer when the handler of <paramref name="type"/> threw and gave none of its own.</summary>
    private protected virtual void DefaultFault(LinkInbound inbound, Exception exception)
    {
    }

    /// <summary>The session becomes the live one: from now on a frame of an older session is dropped.</summary>
    private protected void Fence(long gen) => Volatile.Write(ref _currentGen, gen);

    private protected void Install(LinkSession session)
    {
        // A full fence: a stop that begins now either sees this session or is seen by the check that follows the install.
        Interlocked.Exchange(ref _session, session);
        Counters.CountUp();
    }

    private protected LinkSession? Installed => Volatile.Read(ref _session);

    private protected void StartReader(LinkSession session)
    {
        var reader = new Thread(() => RunReader(session)) { IsBackground = true, Name = "battle-link reader" };
        session.Reader = reader;
        reader.Start();
    }

    /// <summary>The reader: frames until the session ends; a frame read after a newer session took over is dropped.</summary>
    private void RunReader(LinkSession session)
    {
        try
        {
            while (session.IsOpen)
            {
                LinkFrame frame;
                try
                {
                    frame = session.Read();
                }
                catch (Exception exception)
                {
                    Lost(session, exception);
                    return;
                }
                if (CurrentGen != session.Gen)
                {
                    Counters.CountStale();
                    session.Close("replaced");
                    return;
                }
                Dispatch(session, frame);
            }
        }
        catch (Exception exception)
        {
            ConsoleLog.Error($"{Side}: the reader of gen {session.Gen} ended on {LinkLines.Describe(exception)}.");
            session.Close("reader failed");
        }
    }

    /// <summary>The session ended on an IO, timeout or frame error: one line, the session closed.</summary>
    private protected void Lost(LinkSession session, Exception exception)
    {
        var because = exception switch
        {
            IOException { InnerException: SocketException { SocketErrorCode: SocketError.TimedOut } } =>
                $"no frame for {LinkSession.SilenceMs / 1000} s",
            EndOfStreamException => "the peer closed it",
            _ => LinkLines.Describe(exception),
        };
        if (!session.Close(because))
            return;
        Counters.CountDown();
        if (!Stopping && CurrentGen == session.Gen)
            Lines.Warn("down", $"{Side} down (gen {session.Gen}): {because}.");
    }

    internal void Dispatch(LinkSession session, LinkFrame frame)
    {
        Counters.CountReceived();
        if (session.Mode == LinkMode.Refuse && (byte)frame.Type >= (byte)LinkType.CreateMatch)
        {
            Counters.CountRefusedByMode();
            Lines.Warn("refuse-mode", $"{Side}: {LinkLines.Frame(frame.Type, frame.Seq, frame.Length)} dropped: the link is in mode Refuse.");
            return;
        }
        try
        {
            if (BuiltIn(session, frame))
                return;
        }
        catch (Exception exception)
        {
            Counters.CountFault();
            if (Lines.For(frame.Type).Admit($"{Side}: {LinkLines.Frame(frame.Type, frame.Seq, frame.Length)} failed " +
                    $"({LinkLines.Describe(exception)}); the link stays up.") is { } line)
                ConsoleLog.Warning(line);
            return;
        }
        if (Volatile.Read(ref _routes[(byte)frame.Type]) is not { } route)
        {
            Counters.CountUnrouted();
            Lines.Warn("unrouted", $"{Side}: no handler takes {LinkLines.Frame(frame.Type, frame.Seq, frame.Length)}; dropped.");
            return;
        }
        var inbound = new LinkInbound(this, session, frame);
        try
        {
            route.Handle(inbound);
        }
        catch (Exception exception)
        {
            Counters.CountFault();
            if (Lines.For(frame.Type).Admit($"{Side}: {LinkLines.Frame(frame.Type, frame.Seq, frame.Length)} failed " +
                    $"({LinkLines.Describe(exception)}); the link stays up.") is { } line)
                ConsoleLog.Warning(line);
            try
            {
                if (route.Fault is { } fault)
                    fault(inbound, exception);
                else
                    DefaultFault(inbound, exception);
            }
            catch (Exception second)
            {
                Counters.CountFault();
                if (Lines.For(frame.Type).Admit($"{Side}: the refusal of {LinkLines.Frame(frame.Type, frame.Seq, frame.Length)} " +
                        $"failed too ({LinkLines.Describe(second)}).") is { } line2)
                    ConsoleLog.Warning(line2);
            }
        }
    }

    /// <summary>The writer: up to <paramref name="max"/> frames handed to the session, control lane first.</summary>
    private protected static int WriteQueued(LinkSession session, int max)
    {
        var written = 0;
        while (written < max && session.Take() is { } frame)
        {
            session.Write(frame);
            written++;
        }
        return written;
    }

    /// <summary>The writer: the outbox messages due now for this town's storage.</summary>
    private protected void WriteDue(LinkSession session, List<LinkOutboxEntry> expired)
    {
        expired.Clear();
        var due = Outbox.TakeDue(session.PeerStorage, 256, expired);
        if (due.Count > 0)
        {
            var mark = session.DataHanded;
            while (!session.DataTakenUpTo(mark) && session.Take() is { } frame)
                session.Write(frame);
        }
        foreach (var entry in due)
        {
            if (!session.IsOpen)
                return;
            session.Write(LinkFrames.Encode(entry.Type, entry.Payload));
        }
        if (expired.Count > 0)
            Lines.Warn("expired", $"{Side}: {expired.Count} outbox message(s) reached the end of their life unconfirmed " +
                $"({string.Join(", ", expired.Take(4).Select(entry => $"{LinkLines.Name(entry.Type)} {entry.Key}"))}).");
    }

    /// <summary>Ends the link: no new connection, the session closed, every thread of this end joined (2 s each).</summary>
    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _stopped, 1) == 0)
        {
            try
            {
                Stop();
            }
            catch (Exception exception)
            {
                ConsoleLog.Error($"{Side}: the stop ended on {LinkLines.Describe(exception)}; the rest of the stop goes on.");
            }
        }
        GC.SuppressFinalize(this);
        return ValueTask.CompletedTask;
    }

    private protected abstract void Stop();
}
