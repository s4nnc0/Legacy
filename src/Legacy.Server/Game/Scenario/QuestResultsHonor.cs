namespace Legacy.Server.Game.Scenario;

public static class QuestResultsHonor
{
    /// <summary>The Honor of a success with every count, of a success with a base only, of a success without a base.</summary>
    public const uint Full = 4, BaseOnly = 3, NoBase = 1;

    /// <summary>The Results Honor of an end; 0 for a failure.</summary>
    public static uint Of(bool success, int occupied, int upgrades, int knockouts) =>
        !success ? 0u
        : occupied >= 1 ? (upgrades >= 1 && knockouts >= 1 ? Full : BaseOnly)
        : NoBase;
}
