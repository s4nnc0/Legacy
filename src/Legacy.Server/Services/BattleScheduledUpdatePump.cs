using Legacy.Server.Battle;

namespace Legacy.Server.Services;

/// <summary>Drains a scheduled update without mistaking a clock-boundary crossing for a stalled scheduler.</summary>
public static class BattleScheduledUpdatePump
{
    // The mission bounds its cue queue at sixteen.
    private const int MaximumImmediatePasses = 17;

    public static BattleProtocolResult Process(BattleProtocolProcessor processor, BattleSessionContext session)
    {
        ArgumentNullException.ThrowIfNull(processor);
        ArgumentNullException.ThrowIfNull(session);
        for (var pass = 0; pass < MaximumImmediatePasses; pass++)
        {
            var result = processor.ProcessScheduledUpdate(session);
            if (result.Packets.Count != 0 ||
                session.NextScheduledUpdate is not { } remaining || remaining > TimeSpan.Zero)
                return result;
        }
        throw new InvalidOperationException("Battle scheduled update remained due after bounded processing.");
    }
}
