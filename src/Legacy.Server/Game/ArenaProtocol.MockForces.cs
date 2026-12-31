namespace Legacy.Server.Game;

/// <summary>The Forces of a Mock Battle 0803.</summary>
public static partial class ArenaProtocol
{
    private static volatile bool _universalMockBattles;

    public static bool UniversalMockBattles => _universalMockBattles;

    public static void UseUniversalMockBattles(bool enabled) => _universalMockBattles = enabled;

    public static string UniversalMockBattlesStartLine() => UniversalMockBattles
        ? "Universal Mock Battles: enabled; shared room list, chosen teams, two random distinct factions per room."
        : "Universal Mock Battles: disabled; original faction-local rooms.";

    // Select from the three known supported armies, not from the factions of the host or the players.
    internal static (byte First, byte Second) MockForcePair(bool scenario, int firstIndex, int otherIndex)
    {
        if (firstIndex is < 0 or > 2)
            throw new ArgumentOutOfRangeException(nameof(firstIndex));
        if (otherIndex is < 0 or > 1)
            throw new ArgumentOutOfRangeException(nameof(otherIndex));
        byte[] forces = scenario
            ? [Scenario.ScenarioTen.CaoCao, Scenario.ScenarioTen.SunCe, Scenario.ScenarioTen.LiuBei]
            : [CampaignWorld.Wei, CampaignWorld.Wu, CampaignWorld.Shu];
        var secondIndex = otherIndex >= firstIndex ? otherIndex + 1 : otherIndex;
        return (forces[firstIndex], forces[secondIndex]);
    }

    private static ArenaWireCodec.CreateSettings AssignRandomMockForces(ArenaWireCodec.CreateSettings settings)
    {
        var pair = MockForcePair(Scenario.ScenarioPvpWorld.Active, Random.Shared.Next(3), Random.Shared.Next(2));
        return settings with { OwnForce = pair.First, EnemyForce = pair.Second };
    }

    /// <summary>
    /// The reason a Mock Battle 0803 of a Force <paramref name="force"/> creator is refused, or null for the client's own Forces.
    /// </summary>
    private static string? MockForcesRefusal(ArenaWireCodec.CreateSettings settings, byte force)
    {
        var serverType = CampaignSpectators.ServerTypeOf(force);
        if (settings.OwnForce == serverType && settings.EnemyForce == serverType)
            return null;
        return $"Mock Battle Forces {settings.OwnForce}/{settings.EnemyForce} are not the server type {serverType}/{serverType} " +
            $"the Clerk's create state writes for Force {force}";
    }
}
