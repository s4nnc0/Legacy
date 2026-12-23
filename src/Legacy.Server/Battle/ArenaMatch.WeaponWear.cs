using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Game;
using Legacy.Server.Persistence;
using Legacy.Server.Persistence.Gateway;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    private IReadOnlyList<WeaponWearEntry>? _wearToRecord;

    /// <summary>Hook: the draw of a lost star.</summary>
    internal Func<int, int> WearRoll { get; set; } = bound => Random.Shared.Next(bound);

    /// <summary>The copies this receipt wears (none unless the durability rule is Wear).</summary>
    private IReadOnlyList<WeaponWearEntry> WearEntriesOf(ArenaMatchReceipt receipt)
    {
        if (WeaponDurabilityRule.Rule != WeaponDurabilityTestingRule.Wear)
            return [];
        return WearEntries(Participants.Where(item =>
                receipt.Participants.Any(part => part.CharacterId == item.CharacterId && part.AccountId == item.AccountId)),
            receipt.Participants.Count, (_serverItems & ServerItemTestingRule.Sashes) != 0);
    }

    /// <summary>
    /// One entry for each own copy (not a loan, not the saved fallback); the owner's support item goes with it only when the sashes count.
    /// </summary>
    internal static IReadOnlyList<WeaponWearEntry> WearEntries(IEnumerable<ArenaParticipant> finished, int players, bool sashes) =>
        finished.Where(item => item.Loadout is { WeaponInstanceId: > 0, IsLoan: false })
            .Select(item => new WeaponWearEntry(item.AccountId, item.CharacterId, item.Loadout!.WeaponInstanceId, item.Loadout.Weapon.Rank + 1,
                players, sashes ? item.Loadout.SupportItemId : (ushort)0))
            .ToArray();

    /// <summary>Wears the copies of a receipt that was just saved (never for one already saved).</summary>
    private void RecordWeaponWear(bool? receiptSaved)
    {
        var entries = Interlocked.Exchange(ref _wearToRecord, null);
        if (entries is not { Count: > 0 } || receiptSaved != true || _records is not IWeaponWearRepository wear)
            return;
        try
        {
            foreach (var result in wear.WearWeapons(entries, WearRoll))
                ConsoleLog.Info($"Arena match {Id}: weapon wear, character {result.Entry.CharacterId} copy {result.Entry.WeaponInstanceId} " +
                    $"(level {result.Entry.Level}, {result.Entry.Players} players): {result.Note}.");
        }
        catch (Exception exception) when (_containFaults && Containable(exception))
        {
            // FaultContainment, first (an outage throws IOException): the receipt is saved; the wear entries go to stderr with it, so what
            // was lost is on record.
            if (_receiptForWear is { } receipt)
                Reject(new BattleResult(receipt.MatchId, BattleResultKind.Arena, receipt.FinishedAt, receipt, entries));
            if (FaultLines.Admit($"Arena match {Id}: weapon wear was not saved ({Describe(exception)}); the entries are on " +
                    "stderr (faultContainment).") is { } line)
                LastChance.GuardedLine(!StorageBreaker.IsTransient(exception), line);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            ConsoleLog.Warning($"Arena match {Id}: weapon wear was not saved: {exception.Message}");
        }
    }

    /// <summary>The receipt whose wear is being written (for the stderr line of a wear that faulted).</summary>
    private ArenaMatchReceipt? _receiptForWear;
}
