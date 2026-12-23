namespace Legacy.Server.Persistence;

public sealed partial class JsonGameRepository : IArenaHistoryRepository
{
    public IReadOnlyList<ArenaMatchReceipt> GetRecentArenaReceipts(int accountId, int characterId, IReadOnlyCollection<byte> modes,
        int count)
    {
        ArgumentNullException.ThrowIfNull(modes);
        lock (_gate)
        {
            var character = _state.Characters.FirstOrDefault(item => item.AccountId == accountId && item.Id == characterId);
            if (character is null || count <= 0)
                return [];
            return (_state.ArenaReceipts ?? [])
                .Where(item => item is not null && modes.Contains(item.Mode) && item.FinishedAt >= character.CreatedAt &&
                    item.Participants.Any(participant => participant.AccountId == accountId && participant.CharacterId == characterId))
                .OrderByDescending(item => item.FinishedAt)
                .Take(count)
                .ToArray();
        }
    }
}
