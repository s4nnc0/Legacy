using Legacy.Server.Configuration;

namespace Legacy.Server.Transport;

/// <summary>The end of an idle Game connection (<see cref="GameLifetimeTestingRule"/>).</summary>
public static class GameConnectionLifetime
{
    public static readonly TimeSpan Cap = TimeSpan.FromHours(2);

    private static GameLifetimeTestingRule _rule = GameLifetimeTestingRule.Capped;
    private static TimeSpan _idleWindow = TimeSpan.FromSeconds(180);

    public static GameLifetimeTestingRule Rule => _rule;

    public static TimeSpan IdleWindow => _idleWindow;

    public static void Use(GameLifetimeTestingRule rule) => _rule = rule;

    /// <summary>
    /// Right after the connection's 2 h deadline is set: under Idle the deadline becomes one window from now (a later CancelAfter replaces
    /// the earlier one); under Capped the 2 h stay.
    /// </summary>
    public static void Start(CancellationTokenSource connection) => Touch(connection);

    /// <summary>After each complete packet: under Idle the deadline moves to a full window from now.</summary>
    public static void Touch(CancellationTokenSource connection)
    {
        if (_rule != GameLifetimeTestingRule.Idle)
            return;
        try
        {
            connection.CancelAfter(_idleWindow);
        }
        catch (ObjectDisposedException)
        {
        }
    }
}
