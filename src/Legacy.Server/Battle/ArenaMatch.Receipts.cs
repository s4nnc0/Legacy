using Legacy.Server.Diagnostics;
using Legacy.Server.Persistence;
using Legacy.Server.Persistence.Gateway;

namespace Legacy.Server.Battle;

/// <summary>
/// The receipt of a finished match (the players' records and the War Records → Statistics rows) is written by
/// <see cref="IArenaRecordRepository.RecordArenaMatch"/>, a save of the whole state.
/// </summary>
public sealed partial class ArenaMatch
{
    private ArenaMatchReceipt? _receiptToRecord;

    internal Action? BeforeRecording { get; set; }

    private void RecordFinishedMatch()
    {
        if (NpcHitTraceOn) WriteNpcHitTrace();
        if (HitAuditOn) WriteHitAudit();
        if (RecordAsBattleResult()) return;
        var receipt = Interlocked.Exchange(ref _receiptToRecord, null);
        if (receipt is null)
            return;
        if (_remote is not null) { LoseRemoteResult(); return; }
        BeforeRecording?.Invoke();
        try
        {
            var saved = Volatile.Read(ref _records)?.RecordArenaMatch(receipt);
            ConsoleLog.Info($"Arena match {Id}: records {(saved switch { true => "saved", false => "already saved", null => "not kept by this repository" })}.");
            if (_containFaults) _receiptForWear = receipt;
            RecordWeaponWear(saved);
        }
        catch (Exception exception) when (_containFaults && Containable(exception))
        {
            Reject(new BattleResult(receipt.MatchId, BattleResultKind.Arena, receipt.FinishedAt, receipt, _wearToRecord ?? []));
            if (FaultLines.Admit($"Arena match {Id}: records were not saved ({Describe(exception)}); the receipt is on stderr " +
                    "(faultContainment).") is { } line)
                LastChance.GuardedLine(!StorageBreaker.IsTransient(exception), line);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            ConsoleLog.Warning($"Arena match {Id}: records were not saved: {exception.Message}");
        }
    }
}
