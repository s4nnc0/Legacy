using System.Text.Json.Serialization;
using Legacy.Server.Domain;
using Legacy.Server.Game;

namespace Legacy.Server.Persistence;

/// <summary>The guilds of the JSON storage (<see cref="GuildStore"/>): one record per guild and one per member.</summary>
public sealed partial class JsonGameRepository
{
    private sealed record GuildRow(int Id, string Name, byte Motto, byte Capacity, DateTimeOffset CreatedAt);

    private sealed record GuildMemberRow(int GuildId, int AccountId, int CharacterId, DateTimeOffset CharacterCreatedAt, byte Rank, DateTimeOffset JoinedAt);

    /// <summary>When a character left its last guild; only under <see cref="GuildRules.WaitingRule"/>.</summary>
    private sealed record GuildDepartureRow(int AccountId, int CharacterId, DateTimeOffset CharacterCreatedAt, DateTimeOffset LeftAt);

    private sealed partial class State
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<GuildRow>? Guilds { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<GuildMemberRow>? GuildMembers { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<GuildDepartureRow>? GuildDepartures { get; set; }
    }

    internal IReadOnlyList<GuildRecord> Guilds()
    {
        lock (_gate)
            return ReadGuilds(CharacterIndex(), GuildRules.Now());
    }

    internal GuildResult CreateGuild(FriendKey master, string name, byte motto, byte capacity, int mostGuilds, TimeSpan wait) =>
        WriteGuild(master, wait, (guilds, character, waits, now) =>
            GuildLedger.Create(guilds, character, name, motto, capacity, mostGuilds, waits, now));

    internal GuildResult JoinGuild(int guildId, DateTimeOffset guildCreatedAt, FriendKey key, byte rank, TimeSpan wait) =>
        WriteGuild(key, wait, (guilds, character, waits, now) =>
            GuildLedger.Join(guilds, guildId, guildCreatedAt, character, rank, waits, now));

    internal GuildResult LeaveGuild(FriendKey key, TimeSpan wait) =>
        WriteGuild(key, wait, (guilds, character, _, _) => GuildLedger.Leave(guilds, character.Id));

    internal GuildResult DisbandGuild(FriendKey master, TimeSpan wait) =>
        WriteGuild(master, wait, (guilds, character, _, _) => GuildLedger.Disband(guilds, character.Id));

    internal GuildResult ChangeGuildMember(FriendKey actor, int target, GuildStep step, byte rank, TimeSpan wait) =>
        WriteGuild(actor, wait, (guilds, character, _, _) => GuildLedger.Member(guilds, character.Id, target, step, rank));

    internal bool WaitsForGuild(FriendKey key, TimeSpan wait)
    {
        lock (_gate)
            return StoredCharacter(key) is { } character && Waits(character, wait, GuildRules.Now());
    }

    private bool Waits(Character character, TimeSpan wait, DateTimeOffset now) => wait > TimeSpan.Zero &&
        (_state.GuildDepartures ?? []).Any(row => row is not null && row.CharacterId == character.Id && row.AccountId == character.AccountId &&
            row.CharacterCreatedAt == character.CreatedAt && now - row.LeftAt < wait);

    private GuildResult WriteGuild(FriendKey key, TimeSpan wait,
        Func<IReadOnlyList<GuildRecord>, Character, bool, DateTimeOffset, GuildLedger.Change> decide)
    {
        lock (_gate)
        {
            if (StoredCharacter(key) is not { } character)
                return new GuildResult(GuildOutcome.UnknownCharacter);
            var now = GuildRules.Now();
            var characters = CharacterIndex();
            var guilds = ReadGuilds(characters, now);
            var change = decide(guilds, character, Waits(character, wait, now), now);
            if (change.Outcome != GuildOutcome.Applied)
                return new GuildResult(change.Outcome);
            var after = change.After;
            if (after is not null && change.Before is null)
                after = after with { Id = (_state.Guilds ?? []).Where(row => row is not null).Select(row => row.Id).DefaultIfEmpty().Max() + 1 };
            var kept = guilds.Where(guild => guild.Id != change.Before?.Id).ToList();
            if (after is not null)
                kept.Add(after);
            var departures = _state.GuildDepartures;
            if (wait > TimeSpan.Zero)
            {
                var gone = GuildLedger.Gone(change).ToArray();
                departures = [.. (departures ?? []).Where(row => row is not null && now - row.LeftAt < wait && gone.All(member => member.CharacterId != row.CharacterId)),
                    .. gone.Select(member => new GuildDepartureRow(member.AccountId, member.CharacterId, characters[member.CharacterId].CreatedAt, now))];
                if (departures.Count == 0)
                    departures = null;
            }
            SaveGuilds([.. kept.OrderBy(guild => guild.Id)], characters, departures);
            return new GuildResult(GuildOutcome.Applied, after?.Id ?? change.Before!.Id, after, GuildStore.NextRevision());
        }
    }

    /// <summary>The guilds of the state with their live members, settled; the first record of an id or of a character counts.</summary>
    private List<GuildRecord> ReadGuilds(Dictionary<int, Character> characters, DateTimeOffset now)
    {
        var guilds = new List<GuildRecord>();
        if (_state.Guilds is not { } rows)
            return guilds;
        var members = new Dictionary<int, List<GuildMember>>();
        var seen = new HashSet<int>();
        foreach (var row in _state.GuildMembers ?? [])
            if (row is not null && characters.TryGetValue(row.CharacterId, out var character) && character.AccountId == row.AccountId &&
                character.CreatedAt == row.CharacterCreatedAt && seen.Add(row.CharacterId))
            {
                if (!members.TryGetValue(row.GuildId, out var list))
                    members[row.GuildId] = list = [];
                list.Add(new GuildMember(row.AccountId, row.CharacterId, character.Name, character.Origin, row.Rank, row.JoinedAt));
            }
        foreach (var row in rows)
            if (row is not null && members.Remove(row.Id, out var list))
                guilds.Add(new GuildRecord(row.Id, row.Name ?? "", row.Motto, row.Capacity, row.CreatedAt, GuildRules.Settle(list, now)));
        return guilds;
    }

    /// <summary>Writes the guilds as they are now, putting the previous lists back when the save fails.</summary>
    private void SaveGuilds(List<GuildRecord> guilds, Dictionary<int, Character> characters, List<GuildDepartureRow>? departures)
    {
        var (previous, previousMembers, previousDepartures) = (_state.Guilds, _state.GuildMembers, _state.GuildDepartures);
        try
        {
            _state.Guilds = guilds.Count == 0 ? null : [.. guilds.Select(guild => new GuildRow(guild.Id, guild.Name, guild.Motto, guild.Capacity, guild.CreatedAt))];
            _state.GuildMembers = guilds.Count == 0 ? null : [.. guilds.SelectMany(guild => guild.Members.Select(member =>
                new GuildMemberRow(guild.Id, member.AccountId, member.CharacterId, characters[member.CharacterId].CreatedAt, member.Rank, member.JoinedAt)))];
            _state.GuildDepartures = departures;
            Save();
        }
        catch
        {
            (_state.Guilds, _state.GuildMembers, _state.GuildDepartures) = (previous, previousMembers, previousDepartures);
            throw;
        }
    }
}
