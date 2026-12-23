using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game;

public static class ArenaStatistics
{
    public static readonly IReadOnlyCollection<byte> CountedModes = [0, 1, 16];

    /// <summary>A battle shorter than this (a forfeit while loading) is not one of the recent battles.</summary>
    public const int MinimumSeconds = 60;

    public static WarRecordsWireCodec.BattleRecord WithPvp(WarRecordsWireCodec.BattleRecord record, IGameRepository repository,
        Character character)
    {
        if (repository is not IArenaRecordRepository arena)
            return record;
        var kinds = CountedModes.Select(mode => arena.GetArenaRecord(character.AccountId, character.Id, mode))
            .Where(item => item is not null).Select(item => item!).ToArray();
        if (kinds.Length == 0)
            return record;
        var campaignSeconds = record.PlayTimeMinutes * 60;
        return record with
        {
            PlayTimeMinutes = (int)Math.Min(int.MaxValue, ((long)campaignSeconds + kinds.Sum(item => (long)item.PlaySeconds)) / 60),
            Sorties = record.Sorties + kinds.Sum(item => item.Matches),
            SortieVictories = record.SortieVictories + kinds.Sum(item => item.Victories),
            SortieDefeats = record.SortieDefeats + kinds.Sum(item => item.Defeats),
        };
    }

    public static WarRecordsWireCodec.RecentBattles Recent(IGameRepository repository, GameSessionContext session, Character character)
    {
        if (repository is not IArenaHistoryRepository history)
            return WarRecordsWireCodec.RecentBattles.Empty;
        var battles = history.GetRecentArenaReceipts(character.AccountId, character.Id, CountedModes, int.MaxValue)
            .Select(receipt => (Receipt: receipt, Player: receipt.Participants.FirstOrDefault(item =>
                item.AccountId == character.AccountId && item.CharacterId == character.Id)))
            .Where(item => item.Player is { TotalKnockouts: not null } && item.Receipt.ElapsedSeconds >= MinimumSeconds)
            .Take(WarRecordsWireCodec.RecentBattleCapacity)
            .Select(item => (Decided: item.Player!.Victory || item.Player.Defeat, Row: new WarRecordsWireCodec.RecentBattleRow(
                item.Player.Victory, item.Receipt.ElapsedSeconds, item.Player.Occupied ?? 0, item.Player.TotalKnockouts ?? 0,
                item.Player.Upgrades ?? 0, item.Player.Knockouts, item.Player.Withdrawals)))
            .ToArray();
        var rows = battles.Where(item => item.Decided).Concat(battles.Where(item => !item.Decided)).Select(item => item.Row).ToArray();
        var decided = battles.Count(item => item.Decided);
        if (rows.Length > 0)
            ConsoleLog.Info($"Game[{session.ConnectionId}] Statistics of character {character.Id} ({character.Name}): {rows.Length} " +
                $"battle(s), {rows.Count(row => row.Victory)} win(s) and {decided - rows.Count(row => row.Victory)} loss(es), " +
                $"{rows.Sum(row => row.LengthSeconds)} s, occupy {rows.Sum(row => row.Occupied)}, K.O.s {rows.Sum(row => row.Knockouts)}, " +
                $"upgrades {rows.Sum(row => row.Upgrades)}, commanders {rows.Sum(row => row.CommandersDefeated)}, " +
                $"withdrawals {rows.Sum(row => row.Withdrawals)}.");
        return new WarRecordsWireCodec.RecentBattles(rows, decided);
    }
}
