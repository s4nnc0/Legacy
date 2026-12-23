using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Transport;

public abstract class TcpService : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly ConcurrentDictionary<long, Task> _clients = new();
    private long _nextClientId;

    protected TcpService(string name, IPEndPoint endpoint)
    {
        Name = name;
        EndPoint = endpoint;
        _listener = new TcpListener(endpoint);
    }

    public string Name { get; }
    public IPEndPoint EndPoint { get; }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        _listener.Start();
        ConsoleLog.Success($"{Name} listening on {EndPoint}.");
        try
        {
            if (AcceptErrors.Active) await AcceptErrors.RunAsync(_listener, Name, accepted => { var acceptedId = Interlocked.Increment(ref _nextClientId); var acceptedTask = HandleTrackedAsync(acceptedId, accepted, cancellationToken); _clients[acceptedId] = acceptedTask; _ = acceptedTask.ContinueWith(completed => _clients.TryRemove(acceptedId, out var _), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default); }, cancellationToken); else
            while (!cancellationToken.IsCancellationRequested)
            {
                var client = await _listener.AcceptTcpClientAsync(cancellationToken);
                if (ConnectionRateLimiter.Closes(_listener, client)) continue;
                var clientId = Interlocked.Increment(ref _nextClientId);
                var task = HandleTrackedAsync(clientId, client, cancellationToken);
                _clients[clientId] = task;
                _ = task.ContinueWith(
                    completedTask =>
                    {
                        _ = completedTask;
                        _clients.TryRemove(clientId, out var removedTask);
                        _ = removedTask;
                    },
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        finally
        {
            _listener.Stop();
            await Task.WhenAll(_clients.Values);
        }
    }

    protected abstract Task HandleClientAsync(
        long clientId,
        TcpClient client,
        CancellationToken cancellationToken);

    private async Task HandleTrackedAsync(
        long clientId,
        TcpClient client,
        CancellationToken cancellationToken)
    {
        using (client)
        {
            try
            {
                await AcceptHandoff.YieldAsync();
                if (ConnectionLimits.Active) { using var place = ConnectionLimits.Enter(Name, EndPoint, clientId, client); if (place is null) return; ConsoleLog.Info($"{Name}[{clientId}] accepted {client.Client.RemoteEndPoint}."); await HandleClientAsync(clientId, client, cancellationToken); return; } else
                ConsoleLog.Info($"{Name}[{clientId}] accepted {client.Client.RemoteEndPoint}.");
                await HandleClientAsync(clientId, client, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
            catch (Exception exception)
            {
                ConsoleLog.Warning($"{Name}[{clientId}] {exception.GetType().Name}: {exception.Message}");
            }
        }
    }

    public ValueTask DisposeAsync()
    {
        _listener.Dispose();
        return ValueTask.CompletedTask;
    }
}
