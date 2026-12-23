using System.Net.Sockets;

namespace Legacy.Server.Battle.Split;

/// <summary>One authenticated connection of the link, with its generation.</summary>
internal sealed class LinkSession
{
    public const int ControlCapacity = 64;
    public const int DataCapacity = 4096;

    /// <summary>The longest silence a live link has (the heartbeat is every second).</summary>
    public const int SilenceMs = 3000;

    /// <summary>The longest a write may wait for the peer to read.</summary>
    public const int SendTimeoutMs = 5000;

    private readonly object _gate = new();
    private readonly Queue<byte[]> _control = new();
    private readonly Queue<byte[]> _data = new();
    private readonly Socket _socket;
    private readonly NetworkStream _stream;
    private int _closed;
    private ulong _seq;
    private long _sent;
    private long _received;
    private long _refused;
    private long _dataHanded;
    private long _dataTaken;
    private string? _closedBecause;

    public LinkSession(Socket socket, long gen, LinkMode mode, string? reason, Guid peerEpoch, Guid peerMvid,
        Guid? peerStorage)
    {
        _socket = socket;
        _stream = new NetworkStream(socket, ownsSocket: false);
        Gen = gen;
        Mode = mode;
        Reason = reason;
        PeerEpoch = peerEpoch;
        PeerMvid = peerMvid;
        PeerStorage = peerStorage;
        StartedAt = Environment.TickCount64;
        socket.ReceiveTimeout = SilenceMs;
        socket.SendTimeout = SendTimeoutMs;
    }

    public long Gen { get; }
    public LinkMode Mode { get; }
    public string? Reason { get; }
    public Guid PeerEpoch { get; }
    public Guid PeerMvid { get; }
    public Guid? PeerStorage { get; }
    public long StartedAt { get; }

    public Thread? Reader { get; set; }
    public Thread? Writer { get; set; }

    public bool IsOpen => Volatile.Read(ref _closed) == 0;
    public string? ClosedBecause => Volatile.Read(ref _closedBecause);
    public long Sent => Interlocked.Read(ref _sent);
    public long Received => Interlocked.Read(ref _received);
    public long Refused { get { lock (_gate) return _refused; } }

    /// <summary>Hands a frame to the writer; false when the lane is full or the session closed (never waits).</summary>
    public bool TryWrite(byte[] frame, bool control)
    {
        lock (_gate)
        {
            var lane = control ? _control : _data;
            if (_closed != 0 || lane.Count >= (control ? ControlCapacity : DataCapacity))
            {
                _refused++;
                return false;
            }
            lane.Enqueue(frame);
            if (!control)
                _dataHanded++;
            Monitor.Pulse(_gate);
            return true;
        }
    }

    /// <summary>The count of frames ever handed to the data lane (a mark for <see cref="DataTakenUpTo"/>).</summary>
    public long DataHanded
    {
        get
        {
            lock (_gate)
                return _dataHanded;
        }
    }

    /// <summary>Whether every frame handed to the data lane up to <paramref name="mark"/> has been taken by the writer.</summary>
    public bool DataTakenUpTo(long mark)
    {
        lock (_gate)
            return _dataTaken >= mark;
    }

    /// <summary>Wakes the writer (an outbox message is due now).</summary>
    public void Signal()
    {
        lock (_gate)
            Monitor.Pulse(_gate);
    }

    /// <summary>The writer waits for a frame, a signal or the close, at most <paramref name="milliseconds"/>.</summary>
    public void Wait(int milliseconds)
    {
        lock (_gate)
            if (_closed == 0 && _control.Count == 0 && _data.Count == 0)
                Monitor.Wait(_gate, milliseconds);
    }

    /// <summary>The next frame to write, control lane first; null when both are empty.</summary>
    public byte[]? Take()
    {
        lock (_gate)
        {
            if (_control.TryDequeue(out var control))
                return control;
            if (!_data.TryDequeue(out var data))
                return null;
            _dataTaken++;
            return data;
        }
    }

    /// <summary>The writer thread only: numbers the frame and writes it whole.</summary>
    public void Write(byte[] frame)
    {
        LinkFrames.Stamp(frame, ++_seq);
        _stream.Write(frame);
        Interlocked.Increment(ref _sent);
    }

    /// <summary>The reader thread only.</summary>
    public LinkFrame Read()
    {
        var frame = LinkFrames.Read(_stream);
        Interlocked.Increment(ref _received);
        return frame;
    }

    /// <summary>Ends the session once: the socket is shut down and closed, the writer wakes, queued frames are dropped.</summary>
    public bool Close(string because)
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0)
            return false;
        Volatile.Write(ref _closedBecause, because);
        try
        {
            _socket.Shutdown(SocketShutdown.Both);
        }
        catch (Exception exception) when (exception is SocketException or ObjectDisposedException)
        {
        }
        _socket.Dispose();
        lock (_gate)
        {
            _control.Clear();
            _data.Clear();
            Monitor.PulseAll(_gate);
        }
        return true;
    }

    public bool JoinReader(TimeSpan limit) => Join(Reader, limit);

    public bool JoinWriter(TimeSpan limit) => Join(Writer, limit);

    public bool ReaderAlive => Reader is { IsAlive: true };

    private static bool Join(Thread? thread, TimeSpan limit) =>
        thread is null || thread == Thread.CurrentThread || !thread.IsAlive || thread.Join(limit);
}
