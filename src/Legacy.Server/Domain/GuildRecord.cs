namespace Legacy.Server.Domain;

/// <summary>One member of a guild.</summary>
public sealed record GuildMember(int AccountId, int CharacterId, string Name, short Origin, byte Rank, DateTimeOffset JoinedAt);

/// <summary>A guild with its members in the order they joined; exactly one of them is the Master.</summary>
public sealed record GuildRecord(int Id, string Name, byte Motto, byte Capacity, DateTimeOffset CreatedAt, IReadOnlyList<GuildMember> Members)
{
    /// <summary>The member of <paramref name="characterId"/>, or null.</summary>
    public GuildMember? Member(int characterId) => Members.FirstOrDefault(member => member.CharacterId == characterId);
}
