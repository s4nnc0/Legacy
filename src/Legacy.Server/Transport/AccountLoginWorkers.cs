using System.Collections.Concurrent;
using Legacy.Server.Configuration;
using Legacy.Server.Login;

namespace Legacy.Server.Transport;

/// <summary>
/// Under <see cref="AcceptHandoffTestingRule.PoolLoginWorkers"/>, the Login connection's 01:01 account login runs on one of a few dedicated
/// threads instead of the Login read loop.
/// </summary>
public static class AccountLoginWorkers
{
    /// <summary>Dedicated threads, a quarter of the cores (1 to 4); one worker answers about 25 logins a second.</summary>
    public static readonly int WorkerCount = Math.Clamp(Environment.ProcessorCount / 4, 1, 4);

    /// <summary>Logins admitted at once, running or waiting for a worker.</summary>
    public const int QueueCapacity = 256;

    private static readonly SemaphoreSlim Admission = new(QueueCapacity, QueueCapacity);
    private static readonly BlockingCollection<Work> Queue = new(new ConcurrentQueue<Work>());
    private static int _started;
    private static long _processed;

    /// <summary>Whether the read loop hands this packet here: only 01:01, only under PoolLoginWorkers.</summary>
    public static bool Takes(ushort opcode) =>
        opcode == (ushort)LoginOpcode.AccountLogin &&
        AcceptHandoff.Rule == AcceptHandoffTestingRule.PoolLoginWorkers;

    /// <summary>The processor's reply to the packet, produced on a worker; its exceptions surface here as thrown.</summary>
    public static Task<byte[]> ProcessAsync(
        LoginProtocolProcessor processor,
        LoginSessionContext session,
        byte[] packet,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(processor);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(packet);
        return RunAsync(() => processor.Process(session, packet), cancellationToken);
    }

    internal static int Waiting => Queue.Count;

    internal static async Task<byte[]> RunAsync(Func<byte[]> body, CancellationToken cancellationToken)
    {
        EnsureStarted();
        await Admission.WaitAsync(cancellationToken);
        var work = new Work(body, cancellationToken);
        Queue.Add(work, CancellationToken.None);
        return await work.Reply.Task;
    }

    private static void EnsureStarted()
    {
        if (Volatile.Read(ref _started) != 0 || Interlocked.Exchange(ref _started, 1) != 0)
            return;
        for (var index = 0; index < WorkerCount; index++)
        {
            new Thread(Drain)
            {
                IsBackground = true,
                Name = $"Login worker {index + 1}",
            }.Start();
        }
    }

    /// <summary>
    /// Runs each admitted login and returns its place before its reply completes, whether the login answers, throws or was cancelled.
    /// </summary>
    private static void Drain()
    {
        foreach (var work in Queue.GetConsumingEnumerable())
        {
            var cancelled = work.Cancellation.IsCancellationRequested;
            byte[]? reply = null;
            Exception? failure = null;
            if (!cancelled)
            {
                try
                {
                    reply = work.Body();
                }
                catch (Exception exception)
                {
                    failure = exception;
                }
                Interlocked.Increment(ref _processed);
            }

            Admission.Release();
            if (cancelled)
                work.Reply.TrySetCanceled(work.Cancellation);
            else if (failure is not null)
                work.Reply.TrySetException(failure);
            else
                work.Reply.TrySetResult(reply!);
        }
    }

    /// <summary>One admitted login.</summary>
    private sealed class Work(Func<byte[]> body, CancellationToken cancellation)
    {
        public Func<byte[]> Body { get; } = body;
        public CancellationToken Cancellation { get; } = cancellation;
        public TaskCompletionSource<byte[]> Reply { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
