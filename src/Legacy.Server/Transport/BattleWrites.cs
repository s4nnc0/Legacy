using System.Net.Sockets;
using System.Threading.Channels;
using Legacy.Server.Battle;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Security;

namespace Legacy.Server.Transport;

/// <summary>Writing a Battle connection's pushed packets (<see cref="BattleWritesTestingRule"/>).</summary>
public static class BattleWrites
{
    /// <summary>At most this many queued batches are merged into one write.</summary>
    public const int MaximumBatches = 32;

    /// <summary>Faulted batches of one connection within <see cref="FaultWindow"/> that close it.</summary>
    public const int FaultsToClose = 3;

    public static readonly TimeSpan FaultWindow = TimeSpan.FromSeconds(60);

    private static readonly AsyncLocal<BattleOutlet?> Writing = new();
    private static volatile bool _contain;

    /// <summary>The lines of skipped batches, across every connection.</summary>
    internal static readonly FaultLineBudget FaultLines = new(10, TimeSpan.FromSeconds(10));

    public static BattleWritesTestingRule Rule { get; private set; } = BattleWritesTestingRule.PerPacket;

    public static void Use(BattleWritesTestingRule rule) =>
        Rule = Enum.IsDefined(rule) ? rule : throw new InvalidDataException($"testing.battleWrites has an unknown value ({(int)rule}).");

    public static FaultContainmentTestingRule FaultRule => _contain ? FaultContainmentTestingRule.Contain : FaultContainmentTestingRule.Off;

    /// <summary>The fault rule of every writer started afterwards and of every write.</summary>
    public static void UseFaults(FaultContainmentTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.faultContainment has an unknown value ({(int)rule}).");
        _contain = rule == FaultContainmentTestingRule.Contain;
    }

    /// <summary>
    /// The connection's writer: sends every queued batch in order, merging the waiting ones under Coalesced; stops at the first failed
    /// write (the connection is gone).
    /// </summary>
    public static async Task PumpAsync(Channel<IReadOnlyList<byte[]>> queue, Func<IReadOnlyList<byte[]>, Task> send,
        long connectionId = 0, BattleOutlet? outlet = null)
    {
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(send);
        if (outlet is not null)
            Writing.Value = outlet;
        var batches = new List<IReadOnlyList<byte[]>>(MaximumBatches);
        await foreach (var first in queue.Reader.ReadAllAsync())
        {
            batches.Clear();
            batches.Add(first);
            if (Rule == BattleWritesTestingRule.Coalesced)
                while (batches.Count < MaximumBatches && queue.Reader.TryRead(out var more))
                    batches.Add(more);
            // FaultContainment: a batch the frame cannot carry is taken out before the merge, so it alone is skipped and the batches merged
            // with it (64:02 among them) are still written.
            if (_contain && !DropUnframed(batches, connectionId, outlet, queue))
                return;
            if (batches.Count == 0)
                continue;
            try
            {
                if (batches.Count == 1)
                    await send(batches[0]);
                else
                {
                    var merged = new List<byte[]>();
                    foreach (var batch in batches)
                        merged.AddRange(batch);
                    await send(merged);
                }
                foreach (var batch in batches)
                    LagLedgerPackets.Written(batch);
            }
            catch (InvalidOperationException exception) when (_contain && exception is not ObjectDisposedException)
            {
                // Not what a closed socket throws (IOException, ObjectDisposedException): the writer cannot go on, so the connection is
                // closed rather than left open without pushes.
                queue.Writer.TryComplete();
                if (FaultLines.Admit($"Battle[{connectionId}] the writer stopped: {ArenaMatch.Describe(exception)}; the connection " +
                        "is closed (faultContainment).") is { } line)
                    LastChance.GuardedLine(false, line);
                outlet?.Condemn("its writer stopped");
                return;
            }
            catch (Exception exception) when (exception is IOException or ObjectDisposedException or
                OperationCanceledException or InvalidOperationException)
            {
                queue.Writer.TryComplete();
                return;
            }
            catch (Exception exception) when (_contain && exception is not (OutOfMemoryException or InsufficientExecutionStackException))
            {
                var packets = 0;
                foreach (var batch in batches)
                    packets += batch.Count;
                if (Faulted(connectionId, outlet, queue, $"{batches.Count} batch(es), {packets} packet(s)", ArenaMatch.Describe(exception)))
                    return;
            }
        }
    }

    /// <summary>
    /// One skipped write of a writer under contain: counted in the connection's fault window, one warning line within the budget (a log
    /// write that throws does not leave the writer).
    /// </summary>
    private static bool Faulted(long connectionId, BattleOutlet? outlet, Channel<IReadOnlyList<byte[]>> queue, string what, string why)
    {
        var faults = outlet?.NoteFault() ?? 1;
        var closing = faults >= FaultsToClose;
        if (FaultLines.Admit($"Battle[{connectionId}] push batch skipped ({what}): {why}; {faults} within {FaultWindow.TotalSeconds:0} s" +
                (closing ? "; the connection is closed" : "; the writer goes on") + " (faultContainment).") is { } line)
            LastChance.GuardedLine(false, line);
        if (!closing)
            return false;
        queue.Writer.TryComplete();
        outlet?.Condemn("its writer faulted " + faults + " times");
        return true;
    }

    /// <summary>Whether a packet fits a Battle frame (2 bytes of opcode at least, at most the frame's length).</summary>
    private static bool Framed(byte[]? packet) =>
        packet is not null && packet.Length is >= 2 and <= BattleTransportFrames.MaximumResponseLength;

    /// <summary>
    /// Under contain, before a merge: every batch with a packet the frame cannot carry is taken out, each one a skipped write; false when
    /// that closed the connection.
    /// </summary>
    private static bool DropUnframed(List<IReadOnlyList<byte[]>> batches, long connectionId, BattleOutlet? outlet,
        Channel<IReadOnlyList<byte[]>> queue)
    {
        for (var index = 0; index < batches.Count; index++)
        {
            var batch = batches[index];
            var bad = -1;
            for (var packet = 0; packet < batch.Count && bad < 0; packet++)
                if (!Framed(batch[packet]))
                    bad = packet;
            if (bad < 0)
                continue;
            batches.RemoveAt(index--);
            if (Faulted(connectionId, outlet, queue, $"1 batch of {batch.Count} packet(s), the others of this write go on",
                    $"a pushed packet of {batch[bad]?.Length.ToString() ?? "no"} bytes; a Battle frame carries 2..{BattleTransportFrames.MaximumResponseLength}"))
                return false;
        }
        return true;
    }

    /// <summary>Encrypts and writes the packets in order: one write per packet, or one write for all under Coalesced.</summary>
    public static async Task SendAsync(Stream stream, LegacySessionCipher cipher, IReadOnlyList<byte[]> packets,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(cipher);
        ArgumentNullException.ThrowIfNull(packets);
        if (ArenaBattleChannel.OutboxRule == BattleOutboxTestingRule.Bounded)
            Writing.Value?.Learn(stream);
        if (_contain)
        {
            Writing.Value?.Learn(stream);
            // Before the first Encrypt: a packet the frame cannot carry refuses the whole batch with the cipher untouched.
            for (var index = 0; index < packets.Count; index++)
                if (packets[index] is var packet && (packet is null || packet.Length is < 2 or > BattleTransportFrames.MaximumResponseLength))
                    throw new ArgumentOutOfRangeException(nameof(packets),
                        $"a pushed packet of {packet?.Length.ToString() ?? "no"} bytes; a Battle frame carries 2..{BattleTransportFrames.MaximumResponseLength}");
        }
        if (Rule == BattleWritesTestingRule.PerPacket || packets.Count == 1)
        {
            foreach (var packet in packets)
                await stream.WriteAsync(BattleTransportFrames.EncodeResponse(cipher, packet), cancellationToken);
            return;
        }
        var frames = new byte[packets.Count][];
        var total = 0;
        for (var index = 0; index < packets.Count; index++)
        {
            frames[index] = BattleTransportFrames.EncodeResponse(cipher, packets[index]);
            total += frames[index].Length;
        }
        var buffer = new byte[total];
        var offset = 0;
        foreach (var frame in frames)
        {
            frame.CopyTo(buffer, offset);
            offset += frame.Length;
        }
        await stream.WriteAsync(buffer, cancellationToken);
    }
}

/// <summary>The way out of one Battle connection for its writer and its push queue.</summary>
public sealed class BattleOutlet(long connectionId, Action<BattleOutlet, string>? condemned = null)
{
    private readonly object _gate = new();
    private readonly long[] _faults = new long[BattleWrites.FaultsToClose];
    private int _faultCount;
    private Stream? _stream;
    private int _closed;

    public long ConnectionId => connectionId;

    /// <summary>The clock of the fault window in milliseconds.</summary>
    internal Func<long> Clock { get; set; } = static () => Environment.TickCount64;

    internal bool Closed => Volatile.Read(ref _closed) != 0;

    internal bool KnowsStream => Volatile.Read(ref _stream) is not null;

    /// <summary>The stream of the connection's first write.</summary>
    internal void Learn(Stream stream)
    {
        if (Interlocked.CompareExchange(ref _stream, stream, null) is null && Volatile.Read(ref _closeWanted) != 0)
            CloseStream();
    }

    private int _closeWanted;

    /// <summary>Notes one faulted batch; returns how many fell within the fault window, this one included.</summary>
    internal int NoteFault()
    {
        var now = Clock();
        var window = (long)BattleWrites.FaultWindow.TotalMilliseconds;
        lock (_gate)
        {
            _faults[_faultCount++ % _faults.Length] = now;
            var recent = 0;
            for (var index = 0; index < Math.Min(_faultCount, _faults.Length); index++)
                if (now - _faults[index] < window)
                    recent++;
            return recent;
        }
    }

    /// <summary>Closes the connection once (the caller's reason goes to the owner's line); false when it was closed before.</summary>
    internal bool Condemn(string reason)
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0)
            return false;
        condemned?.Invoke(this, reason);
        return true;
    }

    internal bool ShutdownSend()
    {
        if (Volatile.Read(ref _stream) is not NetworkStream network)
            return false;
        try
        {
            network.Socket.Shutdown(SocketShutdown.Send);
            return true;
        }
        catch (Exception exception) when (exception is SocketException or ObjectDisposedException)
        {
            return false;
        }
    }

    /// <summary>Closes the stream its first write used: the read loop's pending read ends and the connection goes as a lost one.</summary>
    internal bool CloseStream()
    {
        Interlocked.Exchange(ref _closeWanted, 1);
        if (Volatile.Read(ref _stream) is not { } stream)
            return false;
        if (stream is NetworkStream network)
        {
            try
            {
                network.Socket.Shutdown(SocketShutdown.Both);
            }
            catch (Exception exception) when (exception is SocketException or ObjectDisposedException)
            {
                // Already shut or closed: the dispose below ends what is left.
            }
        }
        stream.Dispose();
        return true;
    }
}
