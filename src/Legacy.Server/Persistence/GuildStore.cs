using Legacy.Server.Domain;
using Legacy.Server.Game;
using Legacy.Server.Persistence.Gateway;
using Legacy.Server.Persistence.Postgres;

namespace Legacy.Server.Persistence;

/// <summary>The outcome of a write of a guild.</summary>
public enum GuildOutcome
{
    Applied,

    /// <summary>The character is a member of a guild already.</summary>
    AlreadyMember,

    /// <summary>The character is a member of no guild.</summary>
    NotMember,

    /// <summary>Only the Master may do it.</summary>
    NotMaster,

    /// <summary>The Master may not leave its guild.</summary>
    MasterStays,

    /// <summary>Another guild has the name, without regard to case.</summary>
    NameTaken,

    /// <summary>The name is not one of <see cref="GuildRules.ValidName"/>.</summary>
    NameRefused,

    /// <summary>The server holds as many guilds as it may.</summary>
    TooManyGuilds,

    /// <summary>The guild holds as many members as it may.</summary>
    Full,

    /// <summary>There is no such guild (any longer).</summary>
    NoGuild,

    /// <summary>The character left its last guild less than the waiting period ago.</summary>
    Waiting,

    /// <summary>The character is not stored (deleted, or another account's id).</summary>
    UnknownCharacter,

    /// <summary>The storage keeps no guilds.</summary>
    Unsupported,

    /// <summary>The character's rank does not allow it (<see cref="GuildRules.May"/>).</summary>
    NoRight,

    /// <summary>
    /// The other one is no member of the character's guild (any longer), is the character itself, or holds a rank it may not be done to.
    /// </summary>
    NotThatMember,
}

/// <summary>What a member may do to another member of its guild.</summary>
public enum GuildStep
{
    /// <summary>0C15: the other gets the rank asked for.</summary>
    Appoint,

    /// <summary>0C16: the other, of a rank above Common, is a Common member.</summary>
    Dismiss,

    /// <summary>0C06: the other's membership ends.</summary>
    Expel,

    /// <summary>0C07: the other is the Master, the Master an Officer.</summary>
    Delegate,
}

/// <summary>What a write did: its outcome.</summary>
public sealed record GuildResult(GuildOutcome Outcome, int GuildId = 0, GuildRecord? Guild = null, long Revision = 0);

/// <summary>The guilds, kept beside the characters.</summary>
internal static class GuildStore
{
    private static long s_revision;

    /// <summary>The next number of a write; taken under the storage's own exclusion of guild writes.</summary>
    internal static long NextRevision() => Interlocked.Increment(ref s_revision);

    /// <summary>The number of the last write.</summary>
    internal static long LastRevision => Interlocked.Read(ref s_revision);

    public static bool Supports(IGameRepository repository) => repository switch
    {
        PersistenceGateway gateway => gateway.HoldsGuilds,
        JsonGameRepository or PostgresGameRepository => true,
        _ => false,
    };

    /// <summary>
    /// A failure every call of a storage raises while it is set (the server never sets it), as a storage that cannot be reached.
    /// </summary>
    internal static Exception? Fault { get; set; }

    /// <summary>
    /// A failure every write raises after the storage applied it (the server never sets it), as a connection lost during the commit.
    /// </summary>
    internal static Exception? FaultAfterWrite { get; set; }

    internal static Action<string>? CallProbe { get; set; }

    /// <summary>
    /// Every guild that has a member, by id, its members settled (<see cref="GuildRules.Settle"/>); none when the storage keeps none.
    /// </summary>
    public static IReadOnlyList<GuildRecord> All(IGameRepository repository)
    {
        if (repository is not PersistenceGateway) Enter(nameof(All));
        return repository switch
        {
            PersistenceGateway gateway => gateway.Guilds(),
            JsonGameRepository json => json.Guilds(),
            PostgresGameRepository postgres => postgres.Guilds(),
            _ => [],
        };
    }

    /// <summary>A guild of its one Master; at most <paramref name="mostGuilds"/> in all, its name free without regard to case.</summary>
    public static GuildResult Create(IGameRepository repository, FriendKey master, string name, byte motto, byte capacity, int mostGuilds, TimeSpan wait)
    {
        Check(master);
        if (!GuildRules.ValidName(name))
            return new GuildResult(GuildOutcome.NameRefused);
        if (repository is not PersistenceGateway) Enter(nameof(Create));
        return Written(repository switch
        {
            PersistenceGateway gateway => gateway.CreateGuild(master, name, motto, capacity, mostGuilds, wait),
            JsonGameRepository json => json.CreateGuild(master, name, motto, capacity, mostGuilds, wait),
            PostgresGameRepository postgres => postgres.CreateGuild(master, name, motto, capacity, mostGuilds, wait),
            _ => new GuildResult(GuildOutcome.Unsupported),
        });
    }

    /// <summary>The character joins the guild of that id and creation time with <paramref name="rank"/> while it has room.</summary>
    public static GuildResult Join(IGameRepository repository, int guildId, DateTimeOffset guildCreatedAt, FriendKey character, byte rank, TimeSpan wait)
    {
        Check(character);
        if (repository is not PersistenceGateway) Enter(nameof(Join));
        return Written(repository switch
        {
            PersistenceGateway gateway => gateway.JoinGuild(guildId, guildCreatedAt, character, rank, wait),
            JsonGameRepository json => json.JoinGuild(guildId, guildCreatedAt, character, rank, wait),
            PostgresGameRepository postgres => postgres.JoinGuild(guildId, guildCreatedAt, character, rank, wait),
            _ => new GuildResult(GuildOutcome.Unsupported),
        });
    }

    /// <summary>The character leaves its guild; the Master does not.</summary>
    public static GuildResult Leave(IGameRepository repository, FriendKey character, TimeSpan wait)
    {
        Check(character);
        if (repository is not PersistenceGateway) Enter(nameof(Leave));
        return Written(repository switch
        {
            PersistenceGateway gateway => gateway.LeaveGuild(character, wait),
            JsonGameRepository json => json.LeaveGuild(character, wait),
            PostgresGameRepository postgres => postgres.LeaveGuild(character, wait),
            _ => new GuildResult(GuildOutcome.Unsupported),
        });
    }

    /// <summary>The Master ends its guild with every membership.</summary>
    public static GuildResult Disband(IGameRepository repository, FriendKey master, TimeSpan wait)
    {
        Check(master);
        if (repository is not PersistenceGateway) Enter(nameof(Disband));
        return Written(repository switch
        {
            PersistenceGateway gateway => gateway.DisbandGuild(master, wait),
            JsonGameRepository json => json.DisbandGuild(master, wait),
            PostgresGameRepository postgres => postgres.DisbandGuild(master, wait),
            _ => new GuildResult(GuildOutcome.Unsupported),
        });
    }

    /// <summary>
    /// One member changes another of its guild (<see cref="GuildStep"/>; <paramref name="rank"/> is read for Appoint alone).
    /// </summary>
    public static GuildResult Change(IGameRepository repository, FriendKey actor, int target, GuildStep step, byte rank, TimeSpan wait)
    {
        Check(actor);
        if (repository is not PersistenceGateway) Enter(nameof(Change));
        return Written(repository switch
        {
            PersistenceGateway gateway => gateway.ChangeGuildMember(actor, target, step, rank, wait),
            JsonGameRepository json => json.ChangeGuildMember(actor, target, step, rank, wait),
            PostgresGameRepository postgres => postgres.ChangeGuildMember(actor, target, step, rank, wait),
            _ => new GuildResult(GuildOutcome.Unsupported),
        });
    }

    /// <summary>Whether the character left a guild less than <paramref name="wait"/> ago; no storage is asked for a wait of zero.</summary>
    public static bool Waits(IGameRepository repository, FriendKey character, TimeSpan wait)
    {
        if (wait <= TimeSpan.Zero)
            return false;
        if (repository is not PersistenceGateway) Enter(nameof(Waits));
        return repository switch
        {
            PersistenceGateway gateway => gateway.WaitsForGuild(character, wait),
            JsonGameRepository json => json.WaitsForGuild(character, wait),
            PostgresGameRepository postgres => postgres.WaitsForGuild(character, wait),
            _ => false,
        };
    }

    private static void Enter(string call)
    {
        CallProbe?.Invoke(call);
        if (Fault is { } fault)
            throw fault;
    }

    private static GuildResult Written(GuildResult result) =>
        FaultAfterWrite is { } fault && result.Outcome == GuildOutcome.Applied ? throw fault : result;

    private static void Check(FriendKey character)
    {
        if (character.AccountId <= 0 || character.CharacterId <= 0)
            throw new ArgumentException("A guild names stored characters.", nameof(character));
    }
}

internal static class GuildLedger
{
    internal sealed record Change(GuildOutcome Outcome, GuildRecord? Before = null, GuildRecord? After = null);

    public static Change Create(IReadOnlyList<GuildRecord> guilds, Character master, string name, byte motto, byte capacity, int mostGuilds,
        bool waits, DateTimeOffset now) =>
        GuildOf(guilds, master.Id) is not null ? new Change(GuildOutcome.AlreadyMember)
        : waits ? new Change(GuildOutcome.Waiting)
        : guilds.Count >= mostGuilds ? new Change(GuildOutcome.TooManyGuilds)
        : guilds.Any(guild => string.Equals(guild.Name, name, StringComparison.OrdinalIgnoreCase)) ? new Change(GuildOutcome.NameTaken)
        : new Change(GuildOutcome.Applied, null, new GuildRecord(0, name, motto, capacity, now, [Row(master, GuildRules.Master, now)]));

    public static Change Join(IReadOnlyList<GuildRecord> guilds, int guildId, DateTimeOffset guildCreatedAt, Character character, byte rank,
        bool waits, DateTimeOffset now)
    {
        if (guilds.FirstOrDefault(item => item.Id == guildId && item.CreatedAt == guildCreatedAt) is not { } guild)
            return new Change(GuildOutcome.NoGuild);
        if (GuildOf(guilds, character.Id) is not null)
            return new Change(GuildOutcome.AlreadyMember);
        if (waits)
            return new Change(GuildOutcome.Waiting);
        if (guild.Members.Count >= Math.Min(guild.Capacity, (byte)GuildRules.HardCapacity))
            return new Change(GuildOutcome.Full);
        return new Change(GuildOutcome.Applied, guild, guild with { Members = [.. guild.Members, Row(character, rank, now)] });
    }

    public static Change Leave(IReadOnlyList<GuildRecord> guilds, int characterId)
    {
        if (GuildOf(guilds, characterId) is not { } guild)
            return new Change(GuildOutcome.NotMember);
        if (guild.Member(characterId)!.Rank == GuildRules.Master)
            return new Change(GuildOutcome.MasterStays);
        return new Change(GuildOutcome.Applied, guild, guild with { Members = [.. guild.Members.Where(member => member.CharacterId != characterId)] });
    }

    public static Change Disband(IReadOnlyList<GuildRecord> guilds, int characterId)
    {
        if (GuildOf(guilds, characterId) is not { } guild)
            return new Change(GuildOutcome.NotMember);
        return guild.Member(characterId)!.Rank != GuildRules.Master
            ? new Change(GuildOutcome.NotMaster)
            : new Change(GuildOutcome.Applied, guild);
    }

    public static Change Member(IReadOnlyList<GuildRecord> guilds, int actor, int target, GuildStep step, byte rank)
    {
        if (GuildOf(guilds, actor) is not { } guild)
            return new Change(GuildOutcome.NotMember);
        if (!GuildRules.May(guild.Member(actor)!.Rank, step, rank))
            return new Change(GuildOutcome.NoRight);
        if (target == actor || guild.Member(target) is not { } member || !GuildRules.MayBeDoneTo(member.Rank, step))
            return new Change(GuildOutcome.NotThatMember);
        byte? RankOf(GuildMember item) => step switch
        {
            GuildStep.Expel => item.CharacterId == target ? null : item.Rank,
            GuildStep.Dismiss => item.CharacterId == target ? GuildRules.Common : item.Rank,
            GuildStep.Delegate => item.CharacterId == target ? GuildRules.Master : item.CharacterId == actor ? GuildRules.Officer : item.Rank,
            _ => item.CharacterId == target ? rank : item.Rank,
        };
        return new Change(GuildOutcome.Applied, guild, guild with
        {
            Members = [.. guild.Members.Where(item => RankOf(item) is not null).Select(item => item with { Rank = RankOf(item)!.Value })],
        });
    }

    /// <summary>The members a change took out of the guild (every one of a guild that ended).</summary>
    public static IEnumerable<GuildMember> Gone(Change change) =>
        (change.Before?.Members ?? []).Where(member => change.After?.Member(member.CharacterId) is null);

    private static GuildRecord? GuildOf(IReadOnlyList<GuildRecord> guilds, int characterId) =>
        guilds.FirstOrDefault(guild => guild.Member(characterId) is not null);

    private static GuildMember Row(Character character, byte rank, DateTimeOffset now) =>
        new(character.AccountId, character.Id, character.Name, character.Origin, rank, now);
}
