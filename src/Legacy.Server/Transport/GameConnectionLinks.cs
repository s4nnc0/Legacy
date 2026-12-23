using System.Collections.Concurrent;
using Legacy.Server.Game;

namespace Legacy.Server.Transport;

public static class GameConnectionLinks
{
    private static readonly ConcurrentDictionary<long, CancellationTokenSource> Links = new();

    private sealed class Lease(long connectionId, CancellationTokenSource connection) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                Links.TryRemove(new KeyValuePair<long, CancellationTokenSource>(connectionId, connection));
        }
    }

    private sealed class Nothing : IDisposable
    {
        public static readonly Nothing Instance = new();

        public void Dispose()
        {
        }
    }

    /// <summary>Right after the connection's cancellation exists; dispose when the connection ends.</summary>
    public static IDisposable Link(long connectionId, CancellationTokenSource connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (!GamePushQueue.Active)
            return Nothing.Instance;
        Links[connectionId] = connection;
        return new Lease(connectionId, connection);
    }

    /// <summary>Cancels the connection, if it is still open.</summary>
    public static void Close(long connectionId, string reason)
    {
        if (!Links.TryGetValue(connectionId, out var connection))
            return;
        try
        {
            connection.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The connection ended between the lookup and the close.
        }
    }
}
