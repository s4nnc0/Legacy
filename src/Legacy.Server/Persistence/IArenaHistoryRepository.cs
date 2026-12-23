namespace Legacy.Server.Persistence;

/// <summary>The recent PvP battles of one character, for War Records → Statistics ("Recent Accomplishments").</summary>
public interface IArenaHistoryRepository
{
    IReadOnlyList<ArenaMatchReceipt> GetRecentArenaReceipts(int accountId, int characterId, IReadOnlyCollection<byte> modes, int count);
}
