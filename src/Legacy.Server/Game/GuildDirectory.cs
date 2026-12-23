using Legacy.Server.Domain;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game;

/// <summary>The guilds in memory.</summary>
internal static class GuildDirectory
{
    /// <summary>A character's place: its guild and its own record in it, the rank as it is now.</summary>
    internal sealed record Seat(GuildRecord Guild, GuildMember Member);

    private const int MostReadings = 8;

    private static readonly object Gate = new();
    private static readonly Dictionary<int, GuildRecord> ById = [];
    private static readonly Dictionary<int, int> ByCharacter = [];
    private static readonly Dictionary<int, long> Revisions = [];
    private static IGameRepository? _source;
    private static long _changes;

    private static long _floor;

    internal static object Lock => Gate;

    /// <summary>
    /// The place of a character, or null when it is in no guild; the first question reads the storage and may throw as it does.
    /// </summary>
    public static Seat? Of(IGameRepository repository, int characterId)
    {
        Load(repository);
        return Cached(characterId);
    }

    /// <summary>The place of a character as it is held now, without the storage.</summary>
    public static Seat? Cached(int characterId)
    {
        lock (Gate)
        {
            if (!ByCharacter.TryGetValue(characterId, out var id) || !ById.TryGetValue(id, out var guild) || guild.Member(characterId) is not { } member)
                return null;
            return new Seat(guild, member with { Rank = GuildRules.RankAt(member, GuildRules.Now()) });
        }
    }

    /// <summary>The guild of an id, or null.</summary>
    public static GuildRecord? Guild(IGameRepository repository, int guildId)
    {
        Load(repository);
        lock (Gate)
            return ById.GetValueOrDefault(guildId);
    }

    /// <summary>Whether a guild has the name, without regard to case.</summary>
    public static bool NameTaken(IGameRepository repository, string name)
    {
        Load(repository);
        lock (Gate)
            return ById.Values.Any(guild => string.Equals(guild.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Runs one write of the storage.</summary>
    public static GuildResult Write(Func<GuildResult> write)
    {
        ArgumentNullException.ThrowIfNull(write);
        var applied = false;
        try
        {
            var result = write();
            applied = result.Outcome == GuildOutcome.Applied;
            return result;
        }
        finally
        {
            if (!applied)
                Forget();
        }
    }

    /// <summary>Takes the result of a write that has ended.</summary>
    public static void Take(IGameRepository repository, GuildResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.Outcome != GuildOutcome.Applied)
            return;
        lock (Gate)
        {
            _changes++;
            if (Revisions.TryGetValue(result.GuildId, out var last) && last >= result.Revision)
                return;
            if (result.Revision > _floor)
            {
                Revisions[result.GuildId] = result.Revision;
                PutLocked(result.GuildId, result.Guild);
                return;
            }
            _source = null;
        }
        try
        {
            Load(repository);
        }
        catch (Exception exception) when (Legacy.Server.Game.Guild.IsStorageFault(exception))
        {
            Legacy.Server.Game.Guild.Fault($"guild: the guilds are not read after a write ({exception.GetType().Name}).");
        }
    }

    /// <summary>The storage may hold something else (<see cref="Write"/>): the next question reads it again.</summary>
    public static void Forget()
    {
        lock (Gate)
        {
            _changes++;
            _source = null;
        }
    }

    /// <summary>A character was deleted: it has no place any longer, and the next question reads the storage again.</summary>
    public static void Drop(int characterId)
    {
        lock (Gate)
        {
            _changes++;
            _source = null;
            if (ByCharacter.TryGetValue(characterId, out var id) && ById.TryGetValue(id, out var guild))
                PutLocked(id, guild.Members.Count == 1 ? null : guild with { Members = [.. guild.Members.Where(member => member.CharacterId != characterId)] });
        }
    }

    private static void Load(IGameRepository repository)
    {
        ArgumentNullException.ThrowIfNull(repository);
        for (var reading = 0; reading < MostReadings; reading++)
        {
            long changes;
            lock (Gate)
            {
                if (ReferenceEquals(_source, repository))
                    return;
                changes = _changes;
            }
            var floor = GuildStore.LastRevision;
            var guilds = GuildStore.All(repository);
            lock (Gate)
            {
                if (ReferenceEquals(_source, repository))
                    return;
                if (changes != _changes)
                    continue;
                ClearLocked();
                foreach (var guild in guilds)
                    PutLocked(guild.Id, guild);
                (_source, _floor) = (repository, floor);
                return;
            }
        }
        throw new IOException("The guilds changed during every reading.");
    }

    private static void PutLocked(int id, GuildRecord? guild)
    {
        if (ById.Remove(id, out var before))
            foreach (var member in before.Members)
                if (ByCharacter.GetValueOrDefault(member.CharacterId) == id)
                    ByCharacter.Remove(member.CharacterId);
        if (guild is null)
            return;
        ById[id] = guild;
        foreach (var member in guild.Members)
            ByCharacter[member.CharacterId] = id;
    }

    private static void ClearLocked()
    {
        ById.Clear();
        ByCharacter.Clear();
        Revisions.Clear();
        _source = null;
    }

    /// <summary>Hook: as at the start of the process.</summary>
    internal static void Reset()
    {
        lock (Gate)
        {
            _changes++;
            ClearLocked();
            _floor = 0;
        }
    }
}
