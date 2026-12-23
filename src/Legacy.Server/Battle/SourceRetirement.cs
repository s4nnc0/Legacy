using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Game;

namespace Legacy.Server.Battle;

/// <summary>The retirement of the source Game connection after the Battle bootstrap (<see cref="SourceRetireTestingRule"/>).</summary>
public static class SourceRetirement
{
    /// <summary>The message of the inline failure; the detached one writes the same warning line.</summary>
    public const string LostSourceMessage = "Battle bootstrap lost its exact source Game connection.";

    private static SourceRetireTestingRule _rule = SourceRetireTestingRule.Inline;

    public static SourceRetireTestingRule Rule => _rule;

    public static void Use(SourceRetireTestingRule rule) => _rule = rule;

    /// <summary>Right after the bootstrap answer is written.</summary>
    public static bool TryDetach(BattleAdmission? source, GameConnectionRegistry gameConnections, TimeSpan delay,
        long battleConnectionId, CancellationTokenSource battleConnection, CancellationToken stopping)
    {
        if (_rule != SourceRetireTestingRule.Detached || source is null)
            return false;
        ArgumentNullException.ThrowIfNull(gameConnections);
        return Detach(source, gameConnections.TryRetire, delay, battleConnectionId, battleConnection, stopping);
    }

    internal static bool Detach(BattleAdmission source, Func<BattleAdmission, bool> tryRetire, TimeSpan delay,
        long battleConnectionId, CancellationTokenSource battleConnection, CancellationToken stopping)
    {
        _ = RetireLaterAsync(source, tryRetire, delay, battleConnectionId, battleConnection, stopping);
        return true;
    }

    private static async Task RetireLaterAsync(BattleAdmission source, Func<BattleAdmission, bool> tryRetire, TimeSpan delay,
        long battleConnectionId, CancellationTokenSource battleConnection, CancellationToken stopping)
    {
        try
        {
            await Task.Delay(delay, stopping).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The Battle service stopped within the second: its source Game connection is not retired, and no line.
            return;
        }
        Exception? failure = null;
        try
        {
            if (!tryRetire(source))
                failure = new InvalidDataException(LostSourceMessage);
        }
        catch (Exception exception)
        {
            failure = exception;
        }
        if (failure is null)
            return;
        // The line the service writes for the inline exception (TcpService: "{Name}[{id}] {type}: {message}").
        ConsoleLog.Warning($"Battle[{battleConnectionId}] {failure.GetType().Name}: {failure.Message}");
        ThreadPool.UnsafeQueueUserWorkItem(static connection =>
        {
            try
            {
                connection.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
            catch (AggregateException)
            {
                // A callback of the ending connection failed; the connection is cancelled all the same.
            }
        }, battleConnection, preferLocal: false);
    }
}
