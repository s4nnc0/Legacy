using Legacy.Server.Domain;
using Legacy.Server.Game.Scenario;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game;

/// <summary>The Guild Roster (0C05): each member's rank, name, Status and where it is, from the guilds in memory.</summary>
internal static class GuildRoster
{
    public static byte[] Build(int sequence, GuildDirectory.Seat own, IGameRepository repository)
    {
        ArgumentNullException.ThrowIfNull(own);
        var now = GuildRules.Now();
        var members = own.Guild.Members;
        // A stored guild may hold more than the client's buffer: the own row stays among those that fit.
        if (members.Count > GuildRules.HardCapacity)
            members = [.. members.OrderBy(member => member.CharacterId == own.Member.CharacterId ? 0 : 1).Take(GuildRules.HardCapacity)];
        var states = GuildPresence.StatesOf(members);
        return GuildWire.BuildRoster(sequence, own.Guild.Capacity, [.. members.Select(member =>
        {
            var (name, origin) = GuildWire.LineOf(member);
            var (status, title) = StatusOf(repository, member);
            return new GuildWire.Row(member.CharacterId == own.Member.CharacterId ? GameWireCodec.PlayerEntityId : SocialId.Of(member.CharacterId),
                GuildRules.RankAt(member, now), states[member.CharacterId], name, origin, status, title);
        })]);
    }

    private static (byte Status, byte Title) StatusOf(IGameRepository repository, GuildMember member)
    {
        if (!Configuration.ProgressionRules.Retail)
            return (CharacterStatus.StatusOf(CharacterStatus.Rule), 0);
        var shown = ProgressSnapshot.Read(repository, member.AccountId, member.CharacterId);
        return (shown.Status, shown.StatusTitle);
    }
}
