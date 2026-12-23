using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game.Scenario;

public static class SettlementRetail
{
    [ThreadStatic] private static IGameRepository? t_repository;

    /// <summary>
    /// The storage of the reward panel's packet answered on this thread (<see cref="SettlementProtocol.TryProcess"/> sets it).
    /// </summary>
    public static void Use(IGameRepository? repository) => t_repository = repository;

    /// <summary>Whether the panel on this thread uses the one builder: retail and a storage that settles spoils.</summary>
    public static bool OneBuilder => Configuration.ProgressionRules.Retail && t_repository is { } repository && SpoilsStore.Of(repository) is not null;

    public static (IReadOnlyList<ushort> Pieces, byte Kinds, byte Stack, string Held) Listed(Settlement offered, CharacterProgress progress)
    {
        ArgumentNullException.ThrowIfNull(offered);
        ArgumentNullException.ThrowIfNull(progress);
        if (offered.Items.Count == 0)
            return ([], 0, 0, "");
        if (progress.AppliedRewardKeys.Contains(offered.RewardKey + SettlementProtocol.ItemsKeySuffix, StringComparer.Ordinal))
            return ([], 0, 0, " (its items were decided at an earlier panel; none listed)");
        var kinds = offered.Items.Take(SpoilsReport.MaximumItemKinds).ToArray();
        var pieces = kinds.SelectMany(item => Enumerable.Repeat(item.ItemId, item.Count)).Take(SettlementCodec.MaximumItemPieces).ToArray();
        var note = kinds.Length < offered.Items.Count ? $" ({offered.Items.Count - kinds.Length} kind(s) past {SpoilsReport.MaximumItemKinds} not listed)" : "";
        return (pieces, RetailHouse.ItemTypes, ItemStacks.WireMaximum, note);
    }

    /// <summary>
    /// S2C 035B {seq, 0} after the panel's windows for <paramref name="identity"/>: the snapshot; the empty body when it cannot be built
    /// (never −1).
    /// </summary>
    public static byte[] Inventory(GameSessionContext session, int sequence, CharacterProgressIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(session);
        var repository = t_repository ?? throw new InvalidOperationException("The panel's storage is not set.");
        try
        {
            var character = repository.GetCharacter(identity.AccountId, identity.CharacterId);
            var progress = CharacterProgressStore.Of(repository)?.GetProgress(identity.AccountId, identity.CharacterId);
            var economy = (repository as ICharacterEconomyRepository)?.GetEconomy(identity.AccountId, identity.CharacterId);
            var packet = SpoilsInventory.Of(sequence, new byte[OfficerBonus.HeaderLength], [], economy, progress?.OldCoins,
                character is null ? null : (character, RetailWardrobe.GroupsOf(character, progress, RetailWardrobe.Gear)));
            var (gems, items) = SpoilsInventory.Held(economy);
            ConsoleLog.Info($"Game[{session.ConnectionId}] Reward panel 035B (seq {sequence}): the snapshot after the windows (the one builder), " +
                $"{gems.Count} gem(s), {items.Count} item kind(s), {(progress?.OldCoins ?? []).Count} kind(s) of Old Coins.");
            return packet;
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException)
        {
            ConsoleLog.Warning($"Game[{session.ConnectionId}] Reward panel 035B (seq {sequence}): the snapshot was not built " +
                $"({exception.GetType().Name}: {exception.Message.Split('\n')[0].Trim()}); the empty body.");
            return SettlementCodec.EmptyInventory(sequence);
        }
    }

    /// <summary>C2S 0360 of a shown panel (its token checked).</summary>
    public static void Settle(GameSessionContext session, int sequence, CharacterProgressIdentity identity, string key, IReadOnlyList<ushort> pieces,
        ReadOnlySpan<byte> body)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(pieces);
        var repository = t_repository ?? throw new InvalidOperationException("The panel's storage is not set.");
        var decisions = body.ToArray();
        string outcome;
        try
        {
            var settled = SpoilsStore.Of(repository)?.TrySettleItems(identity, key,
                (progress, economy) => SpoilsRules.Decide(pieces, [], decisions, economy));
            outcome = settled is null ? "no spoils storage, nothing given" : $"{settled.Outcome}: {settled.Grant?.Text ?? "nothing"}";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            outcome = $"the storage failed ({exception.GetType().Name}), nothing given";
        }
        ConsoleLog.Info($"Game[{session.ConnectionId}] Reward panel 0360 (seq {sequence}): items '{key}' {outcome}; answered {{seq, 0}}.");
    }
}
