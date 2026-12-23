using Legacy.Server.Configuration;

namespace Legacy.Server.Transport;

/// <summary>The idle limit of a Battle connection (<see cref="BattleLinkTestingRule"/>).</summary>
public static class BattleLink
{
    private static BattleLinkTestingRule _rule = BattleLinkTestingRule.None;
    private static readonly IdleLinkRegistry Registry = new("Battle", TimeSpan.FromSeconds(180));

    public static BattleLinkTestingRule Rule => _rule;

    public static TimeSpan Window => Registry.Window;

    public static void Use(BattleLinkTestingRule rule) => _rule = rule;

    internal static void UseWindow(TimeSpan window) => Registry.UseWindow(window);

    internal static void UseClock(Func<long>? clock) => Registry.UseClock(clock);

    internal static bool IsRegistered(long clientId, CancellationTokenSource connection) =>
        Registry.IsRegistered(clientId, connection);

    /// <summary>At the top of each Battle loop iteration, before a read is issued.</summary>
    public static void Touch(long clientId, CancellationTokenSource connection, bool realRead)
    {
        if (_rule != BattleLinkTestingRule.Idle)
            return;
        Registry.Touch(clientId, connection, realRead);
    }
}
