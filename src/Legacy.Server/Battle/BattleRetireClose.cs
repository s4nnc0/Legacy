using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

public static class BattleRetireClose
{
    private static volatile BattleRetireCloseTestingRule _rule = BattleRetireCloseTestingRule.Legacy;
    private static long _alreadyEnded, _callbackFaults;

    /// <summary>The text of the line a close that found the Battle connection already ended writes.</summary>
    internal const string AlreadyEndedLine = "the connection had already ended (the client closed its Battle socket within the grace)";

    /// <summary>The text of the line a close whose cancellation callback threw writes.</summary>
    internal const string CallbackFaultLine = "a cancellation callback failed";

    public static BattleRetireCloseTestingRule Rule => _rule;

    /// <summary>True under <see cref="BattleRetireCloseTestingRule.Guarded"/>.</summary>
    public static bool Active => _rule == BattleRetireCloseTestingRule.Guarded;

    public static void Use(BattleRetireCloseTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.battleRetireClose has an unknown value ({(int)rule}).");
        _rule = rule;
    }

    /// <summary>The close to register for a Battle connection: its own cancellation, guarded.</summary>
    public static Action For(long connectionId, CancellationTokenSource connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return () => Close(connectionId, connection);
    }

    internal static void Close(long connectionId, CancellationTokenSource connection)
    {
        try
        {
            connection.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The Battle read loop ended (the client closed the socket) between the Results login and the close.
            var total = Interlocked.Increment(ref _alreadyEnded);
            ConsoleLog.Info($"Battle[{connectionId}] retire close: {AlreadyEndedLine}; {total} in all.");
        }
        catch (AggregateException exception)
        {
            Interlocked.Increment(ref _callbackFaults);
            ConsoleLog.Warning($"Battle[{connectionId}] retire close: {CallbackFaultLine} " +
                $"({exception.InnerException?.Message ?? exception.Message}); the connection is cancelled all the same.");
        }
    }
}
