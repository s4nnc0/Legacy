namespace Legacy.Server.Game;

/// <summary>
/// A Melee room of two Forces of one camp under <see cref="Configuration.ScenarioPvpWorldTestingRule.Scenario"/>
/// (<see cref="Scenario.ScenarioPvpWorld"/>).
/// </summary>
public static partial class ArenaProtocol
{
    private static string? ScenarioPvpWorldCampRefusal(byte own, byte enemy) =>
        Scenario.ScenarioPvpWorld.SameCamp(own, enemy)
            ? $"Forces {own}/{enemy} are of one camp ({CityForceRecords.CampOf(own)}): the room panel and the battle " +
              "would put both on one side (testing.scenarioPvpWorld scenario)"
            : null;
}
