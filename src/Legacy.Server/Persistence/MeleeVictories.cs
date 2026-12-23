using Legacy.Server.Persistence.Gateway;
using Legacy.Server.Persistence.Postgres;

namespace Legacy.Server.Persistence;

/// <summary>A character with Melee victories: its Force, name, origin and server id as stored, and the victories.</summary>
public sealed record MeleeVictor(int CharacterId, byte Force, string Name, short Origin, int ServerId, int Victories);

/// <summary>
/// The storage's part of the Battle Results ranking (<see cref="Game.MainCommandRankings"/>): one read of every character that has won a
/// Melee battle, from the records the battles' ends write.
/// </summary>
internal static class MeleeVictories
{
    /// <summary>The mode of a Melee battle's record (<see cref="Game.PvpKind"/>; Mock 0 and Arena 16 are not in the list).</summary>
    public const byte Mode = 1;

    /// <summary>
    /// The most characters of one read, those with the most victories first: the places of the characters read stay right.
    /// </summary>
    public const int MaximumRows = 20_000;

    /// <summary>The seconds a read may take in the database.</summary>
    public const int ReadSeconds = 10;

    public static bool Supports(IGameRepository? repository) => repository switch
    {
        PersistenceGateway gateway => Supports(gateway.Inner),
        JsonGameRepository or PostgresGameRepository => true,
        _ => false,
    };

    /// <summary>The characters with a Melee victory, most victories first, equal ones by id.</summary>
    public static IReadOnlyList<MeleeVictor> Read(IGameRepository repository) => repository switch
    {
        PersistenceGateway gateway => gateway.ReadMeleeVictors(),
        JsonGameRepository json => json.MeleeVictors(),
        PostgresGameRepository postgres => postgres.MeleeVictors(),
        _ => throw new NotSupportedException($"{repository?.GetType().Name} holds no Melee records."),
    };
}
