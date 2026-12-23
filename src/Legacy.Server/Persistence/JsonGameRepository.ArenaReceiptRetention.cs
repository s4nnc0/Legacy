namespace Legacy.Server.Persistence;

/// <summary>
/// The kept match receipts are bounded: a receipt stays while it is one of the newest <see cref="ReceiptsKeptPerCharacter"/> of at least
/// one of its participants.
/// </summary>
public sealed partial class JsonGameRepository
{
    public const int ReceiptsKeptPerCharacter = 64;

    internal static List<ArenaMatchReceipt> KeepRecentReceipts(List<ArenaMatchReceipt> receipts)
    {
        ArgumentNullException.ThrowIfNull(receipts);
        var byCharacter = new Dictionary<(int AccountId, int CharacterId), List<ArenaMatchReceipt>>();
        foreach (var receipt in receipts)
            foreach (var participant in receipt.Participants)
            {
                var key = (participant.AccountId, participant.CharacterId);
                if (!byCharacter.TryGetValue(key, out var list))
                    byCharacter[key] = list = [];
                list.Add(receipt);
            }
        if (byCharacter.Values.All(list => list.Count <= ReceiptsKeptPerCharacter))
            return receipts;
        var kept = new HashSet<ArenaMatchReceipt>(ReferenceEqualityComparer.Instance);
        foreach (var list in byCharacter.Values)
            foreach (var receipt in list.OrderByDescending(item => item.FinishedAt).Take(ReceiptsKeptPerCharacter))
                kept.Add(receipt);
        return receipts.Where(kept.Contains).ToList();
    }
}
