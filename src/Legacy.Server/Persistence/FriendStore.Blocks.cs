using Legacy.Server.Persistence.Gateway;
using Legacy.Server.Persistence.Postgres;

namespace Legacy.Server.Persistence;

/// <summary>The outcome of a write of the block list.</summary>
public enum BlockOutcome
{
    Applied,

    /// <summary>The character blocks the other one already.</summary>
    AlreadyBlocked,

    /// <summary>The character does not block the other one.</summary>
    NotBlocked,

    /// <summary>The character blocks <see cref="FriendStore.BlockLimit"/> characters already.</summary>
    Full,

    /// <summary>A character is not stored (deleted, or another account's id).</summary>
    UnknownCharacter,

    /// <summary>The storage keeps no friends (neither the JSON nor the PostgreSQL storage, nor the persistence layer over one).</summary>
    Unsupported,
}

/// <summary>A stored character found by its name: its account, id, name and origin as stored.</summary>
public sealed record NamedCharacter(int AccountId, int CharacterId, string Name, short Origin);

/// <summary>The block list beside the friend list.</summary>
internal static partial class FriendStore
{
    /// <summary>The most characters one character blocks.</summary>
    public const int BlockLimit = 100;

    /// <summary>The characters <paramref name="character"/> blocks, oldest block first; none when the storage keeps none.</summary>
    public static IReadOnlyList<FriendEntry> BlocksOf(IGameRepository repository, FriendKey character)
    {
        if (repository is not PersistenceGateway) Enter(nameof(BlocksOf));
        return repository switch
        {
            PersistenceGateway gateway => gateway.BlocksOf(character),
            JsonGameRepository json => json.BlocksOf(character),
            PostgresGameRepository postgres => postgres.BlocksOf(character),
            _ => [],
        };
    }

    /// <summary>The ids of the characters that block <paramref name="character"/>; none when the storage keeps none.</summary>
    public static IReadOnlyList<int> BlockersOf(IGameRepository repository, FriendKey character)
    {
        if (repository is not PersistenceGateway) Enter(nameof(BlockersOf));
        return repository switch
        {
            PersistenceGateway gateway => gateway.BlockersOf(character),
            JsonGameRepository json => json.BlockersOf(character),
            PostgresGameRepository postgres => postgres.BlockersOf(character),
            _ => [],
        };
    }

    public static NamedCharacter? Named(IGameRepository repository, string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (repository is not PersistenceGateway) Enter(nameof(Named));
        return repository switch
        {
            PersistenceGateway gateway => gateway.NamedCharacter(name),
            JsonGameRepository json => json.NamedCharacter(name),
            PostgresGameRepository postgres => postgres.NamedCharacter(name),
            _ => null,
        };
    }

    public static BlockOutcome Block(IGameRepository repository, FriendKey character, FriendKey target, int limit)
    {
        Check(character, target.CharacterId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        if (repository is not PersistenceGateway) Enter(nameof(Block));
        return repository switch
        {
            PersistenceGateway gateway => gateway.Block(character, target, limit),
            JsonGameRepository json => json.Block(character, target, limit),
            PostgresGameRepository postgres => postgres.Block(character, target, limit),
            _ => BlockOutcome.Unsupported,
        };
    }

    public static BlockOutcome Unblock(IGameRepository repository, FriendKey character, int blockedCharacterId)
    {
        Check(character, blockedCharacterId);
        if (repository is not PersistenceGateway) Enter(nameof(Unblock));
        return repository switch
        {
            PersistenceGateway gateway => gateway.Unblock(character, blockedCharacterId),
            JsonGameRepository json => json.Unblock(character, blockedCharacterId),
            PostgresGameRepository postgres => postgres.Unblock(character, blockedCharacterId),
            _ => BlockOutcome.Unsupported,
        };
    }
}
