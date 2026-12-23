namespace Legacy.Server.Persistence.Gateway;

/// <summary>The read of <see cref="MeleeVictories"/> through the layer.</summary>
public sealed partial class PersistenceGateway
{
    internal IReadOnlyList<MeleeVictor> ReadMeleeVictors() => AtStart(() => MeleeVictories.Read(_inner));
}
