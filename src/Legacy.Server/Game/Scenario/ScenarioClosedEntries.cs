namespace Legacy.Server.Game.Scenario;

/// <summary>
/// Scenario 10 under retail: the entry rows of the Campaign and of the PvP battles keep the menu's native refusal
/// (<see cref="CityNpcMenus.BuildRefusal"/>, 10 bytes {opcode, seq, result}, no body).
/// </summary>
public static class ScenarioClosedEntries
{
    /// <summary>The entry tasks closed under scenario 10: Melee 61, Campaign 63, Mock Battle 68, Arena 259, Quick Melee 333.</summary>
    public static IReadOnlyList<ushort> Tasks { get; } =
        [CityNpcMenus.Melee, CityNpcMenus.Campaign, CityNpcMenus.MockBattle, CityNpcMenus.Arena, CityNpcMenus.QuickMelee];

    private static int _openHook;

    /// <summary>Whether the entry row <paramref name="task"/> keeps its native refusal (scenario 10 under retail only).</summary>
    public static bool Closes(ushort task) =>
        ScenarioTen.Active && Volatile.Read(ref _openHook) == 0 && Tasks.Contains(task);

    internal static IDisposable OpenHook()
    {
        Interlocked.Increment(ref _openHook);
        return new Reopened();
    }

    private sealed class Reopened : IDisposable
    {
        private int _done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 0)
                Interlocked.Decrement(ref _openHook);
        }
    }
}
