using Legacy.Server.Persistence.Gateway;
using Legacy.Server.Persistence.Postgres;

namespace Legacy.Server.Persistence;

/// <summary>The outcome of a write of the friend list.</summary>
public enum FriendOutcome
{
    Applied,

    /// <summary>The two characters are friends already (Befriend changes nothing).</summary>
    AlreadyFriends,

    /// <summary>The two characters are not friends (Delete changes nothing).</summary>
    NotFriends,

    /// <summary>The asking character holds <see cref="FriendStore.Limit"/> friends.</summary>
    AskerFull,

    /// <summary>The other character holds <see cref="FriendStore.Limit"/> friends.</summary>
    TargetFull,

    /// <summary>A block stands between the two characters, in either direction.</summary>
    Blocked,

    /// <summary>A character is not stored (deleted, or another account's id).</summary>
    UnknownCharacter,

    /// <summary>The storage keeps no friends (neither the JSON nor the PostgreSQL storage, nor the persistence layer over one).</summary>
    Unsupported,
}

/// <summary>A character and its account, as a request names it.</summary>
public readonly record struct FriendKey(int AccountId, int CharacterId);

/// <summary>One row of a character's friend list: the friend, its name and origin as stored, and when they became friends.</summary>
public sealed record FriendEntry(int AccountId, int CharacterId, string Name, short Origin, DateTimeOffset Since);

/// <summary>The friend list of a character, kept beside the character, not in it.</summary>
internal static partial class FriendStore
{
    /// <summary>The most friends of a character, the requests waiting included.</summary>
    public const int Limit = 100;

    public static bool Supports(IGameRepository repository) => repository switch
    {
        PersistenceGateway gateway => gateway.HoldsFriends,
        JsonGameRepository or PostgresGameRepository => true,
        _ => false,
    };

    /// <summary>
    /// A failure every call of a storage (not of the layer over one) raises while it is set (null: none, the server never sets it), as a
    /// storage that cannot be reached.
    /// </summary>
    internal static Exception? Fault { get; set; }

    internal static Action<string>? CallProbe { get; set; }

    /// <summary>The character's friends (not its blocks), oldest friendship first; none when the storage keeps none.</summary>
    public static IReadOnlyList<FriendEntry> Of(IGameRepository repository, FriendKey character)
    {
        if (repository is not PersistenceGateway) Enter(nameof(Of));
        return repository switch
        {
            PersistenceGateway gateway => gateway.FriendsOf(character),
            JsonGameRepository json => json.FriendsOf(character),
            PostgresGameRepository postgres => postgres.FriendsOf(character),
            _ => [],
        };
    }

    public static FriendOutcome Befriend(IGameRepository repository, FriendKey asker, FriendKey target, int limit)
    {
        Check(asker, target.CharacterId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        if (repository is not PersistenceGateway) Enter(nameof(Befriend));
        return repository switch
        {
            PersistenceGateway gateway => gateway.Befriend(asker, target, limit),
            JsonGameRepository json => json.Befriend(asker, target, limit),
            PostgresGameRepository postgres => postgres.Befriend(asker, target, limit),
            _ => FriendOutcome.Unsupported,
        };
    }

    public static FriendOutcome Unfriend(IGameRepository repository, FriendKey character, int friendCharacterId)
    {
        Check(character, friendCharacterId);
        if (repository is not PersistenceGateway) Enter(nameof(Unfriend));
        return repository switch
        {
            PersistenceGateway gateway => gateway.Unfriend(character, friendCharacterId),
            JsonGameRepository json => json.Unfriend(character, friendCharacterId),
            PostgresGameRepository postgres => postgres.Unfriend(character, friendCharacterId),
            _ => FriendOutcome.Unsupported,
        };
    }

    private static void Enter(string call)
    {
        CallProbe?.Invoke(call);
        if (Fault is { } fault)
            throw fault;
    }

    internal static void Check(FriendKey character, int otherCharacterId)
    {
        if (character.AccountId <= 0 || character.CharacterId <= 0 || otherCharacterId <= 0)
            throw new ArgumentException("A friend list names stored characters.", nameof(character));
        if (character.CharacterId == otherCharacterId)
            throw new ArgumentException("A character is not its own friend.", nameof(otherCharacterId));
    }
}
