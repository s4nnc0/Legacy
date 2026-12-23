using Legacy.Server.Configuration;

namespace Legacy.Server.Transport;

/// <summary>The idle limit of a Login connection (<see cref="LoginLinkTestingRule"/>).</summary>
public static class LoginLink
{
    public static readonly TimeSpan Fixed = TimeSpan.FromMinutes(10);

    private static LoginLinkTestingRule _rule = LoginLinkTestingRule.Fixed;
    private static readonly IdleLinkRegistry Registry = new("Login", TimeSpan.FromSeconds(120));

    public static LoginLinkTestingRule Rule => _rule;

    public static TimeSpan Window => Registry.Window;

    public static void Use(LoginLinkTestingRule rule) => _rule = rule;

    internal static void UseWindow(TimeSpan window) => Registry.UseWindow(window);

    internal static void UseClock(Func<long>? clock) => Registry.UseClock(clock);

    internal static bool IsRegistered(long clientId, CancellationTokenSource connection) =>
        Registry.IsRegistered(clientId, connection);

    /// <summary>Before each read of the Login loop; the first call comes before the first read.</summary>
    public static void Touch(long clientId, CancellationTokenSource connection)
    {
        if (_rule != LoginLinkTestingRule.Idle)
            return;
        Registry.Touch(clientId, connection, realRead: true);
    }
}
