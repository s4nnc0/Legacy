namespace Legacy.Server.Game;

/// <summary>The Forces of a Mock Battle 0803.</summary>
public static partial class ArenaProtocol
{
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
