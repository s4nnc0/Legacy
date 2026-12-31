using Legacy.Server.Domain;

namespace Legacy.Server.Persistence.Gateway;

public sealed partial class PersistenceGateway
{
    internal bool HoldsGuilds => GuildStore.Supports(_inner);

    internal IReadOnlyList<GuildRecord> Guilds() => GuildStore.All(_inner);

    internal bool WaitsForGuild(FriendKey key, TimeSpan wait) => GuildStore.Waits(_inner, key, wait);

    internal GuildResult CreateGuild(FriendKey master, string name, byte motto, byte capacity, int mostGuilds, TimeSpan wait) =>
        TradeGuild(nameof(CreateGuild), master, () => GuildStore.Create(_inner, master, name, motto, capacity, mostGuilds, wait));

    internal GuildResult JoinGuild(int guildId, DateTimeOffset guildCreatedAt, FriendKey key, byte rank, TimeSpan wait) =>
        TradeGuild(nameof(JoinGuild), key, () => GuildStore.Join(_inner, guildId, guildCreatedAt, key, rank, wait));

    internal GuildResult LeaveGuild(FriendKey key, TimeSpan wait) =>
        TradeGuild(nameof(LeaveGuild), key, () => GuildStore.Leave(_inner, key, wait));

    internal GuildResult DisbandGuild(FriendKey master, TimeSpan wait) =>
        TradeGuild(nameof(DisbandGuild), master, () => GuildStore.Disband(_inner, master, wait));

    internal GuildResult ChangeGuildMember(FriendKey actor, int target, GuildStep step, byte rank, TimeSpan wait) =>
        TradeGuild(nameof(ChangeGuildMember), actor, () => GuildStore.Change(_inner, actor, target, step, rank, wait));

    private GuildResult TradeGuild(string call, FriendKey key, Func<GuildResult> write)
    {
        Admit();
        using var request = Barrier(key.CharacterId);
        return Trade(call, key.CharacterId, write);
    }
}
