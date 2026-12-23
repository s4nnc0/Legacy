using Legacy.Server.Configuration;

namespace Legacy.Server.Transport;

/// <summary>The step between a port's accept and a connection's first work (<see cref="AcceptHandoffTestingRule"/>).</summary>
public static class AcceptHandoff
{
    private static volatile AcceptHandoffTestingRule _rule = AcceptHandoffTestingRule.Inline;

    public static AcceptHandoffTestingRule Rule => _rule;

    /// <summary>The rule of every connection accepted afterwards; a number outside the enum means Inline.</summary>
    public static void Use(AcceptHandoffTestingRule rule) =>
        _rule = Enum.IsDefined(rule) ? rule : AcceptHandoffTestingRule.Inline;

    public static ValueTask YieldAsync() =>
        _rule == AcceptHandoffTestingRule.Inline ? ValueTask.CompletedTask : ToPoolAsync();

    private static async ValueTask ToPoolAsync() => await Task.Yield();
}
