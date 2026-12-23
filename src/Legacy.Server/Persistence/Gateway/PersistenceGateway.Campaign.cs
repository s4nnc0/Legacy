using Legacy.Server.Diagnostics;
using Legacy.Server.Persistence.Postgres;

namespace Legacy.Server.Persistence.Gateway;

/// <summary>A finished Campaign battle under <c>testing.persistence: journal</c>, without a hook.</summary>
public sealed partial class PersistenceGateway
{
    /// <summary>The server process a Campaign battle key belongs to (the one PostgreSQL writes as the last battle's process).</summary>
    internal static Guid CampaignProcess => PostgresGameRepository.ProcessId;

    /// <summary>Campaign results committed on the battle's thread, and the ones put in the journal there.</summary>
    private long _campaignCommitted;
    private long _campaignJournaled;

    internal long CampaignCommitted => Interlocked.Read(ref _campaignCommitted);

    internal long CampaignJournaled => Interlocked.Read(ref _campaignJournaled);

    private bool RecordCampaignKeyed(CampaignBattleEntry entry) =>
        RecordCampaignOutcome(entry, fromBattleProcess: false) is CampaignRecordOutcome.Saved or CampaignRecordOutcome.Journaled;

    /// <summary>
    /// A Campaign battle the Battle process finished (<c>testing.battleProcessPve: separate</c>), on the town's results thread.
    /// </summary>
    internal CampaignRecordOutcome RecordCampaignResult(CampaignBattleEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (_journal is null)
            throw new InvalidOperationException("A Campaign battle of the Battle process needs the result journal (testing.persistence: journal).");
        if (entry.ProcessId == Guid.Empty)
            throw new ArgumentException("A Campaign battle of the Battle process names the town process that launched it.", nameof(entry));
        return RecordCampaignOutcome(entry, fromBattleProcess: true);
    }

    private CampaignRecordOutcome RecordCampaignOutcome(CampaignBattleEntry entry, bool fromBattleProcess)
    {
        var journal = _journal!;
        var result = new BattleResult(BattleResults.CampaignResultId(entry.ProcessId, entry.BattleKey, entry.CharacterId),
            BattleResultKind.Campaign, DateTimeOffset.UtcNow, null, [], entry);
        string reason;
        try
        {
            if (journal.Depth > 0)
                reason = $"the journal holds {journal.Depth} result(s) not applied yet, which come first";
            else if (_breaker?.IsOpen == true)
                reason = "the breaker is open";
            else
            {
                try
                {
                    var outcome = _inner is PostgresGameRepository postgres
                        ? postgres.ForPlayer(() => _results.ApplyBattleResult(result, ResultJournal.ReplayRoll))
                        : _results.ApplyBattleResult(result, ResultJournal.ReplayRoll);
                    Interlocked.Increment(ref _campaignCommitted);
                    return outcome.Applied ? CampaignRecordOutcome.Saved : CampaignRecordOutcome.AlreadySaved;
                }
                catch (Exception error) when (StorageBreaker.IsTransient(error))
                {
                    reason = FirstLine(error);
                }
                catch (Exception error)
                {
                    var place = WriteRejected(result, error);
                    Interlocked.Increment(ref _rejected);
                    ConsoleLog.Error($"Storage: the Campaign record of character {entry.CharacterId} (battle {entry.BattleKey}) was not " +
                        $"saved ({error.GetType().Name}): {FirstLine(error)}; the result is written whole to {place}.");
                    return CampaignRecordOutcome.Refused;
                }
            }
            var pending = new PendingResult(result, ResultJournal.ReplayRoll, static _ => { });
            _barrier?.Add(pending);
            if (!journal.TryAppend([pending], out var refusal))
            {
                _barrier?.Remove(pending);
                var text = $"neither committed ({reason}) nor journaled ({refusal})";
                var place = WriteRejected(result, new IOException(text));
                Interlocked.Increment(ref _rejected);
                ConsoleLog.Error($"Storage: the Campaign record of character {entry.CharacterId} (battle {entry.BattleKey}) was {text}; " +
                    $"the result is written whole to {place}" + (fromBattleProcess
                        ? "; the Battle process keeps it and sends it again."
                        : ", and its 64:02 still leaves (the record is not counted)."));
                throw new IOException($"Storage: the Campaign record of character {entry.CharacterId} was {text}; it is written " +
                    $"whole to {place}.");
            }
            pending.Release(BattleResults.Journaled);
            _queue?.JournalGrew();
            Interlocked.Increment(ref _campaignJournaled);
            ConsoleLog.Warning($"Storage: the Campaign record of character {entry.CharacterId} (battle {entry.BattleKey}) is in the " +
                $"journal ({reason}); " + (fromBattleProcess
                    ? "the Battle process is told after the journal's fsync"
                    : "its 64:02 leaves after the journal's fsync") + ", and the storage applies it once it answers.");
            return CampaignRecordOutcome.Journaled;
        }
        finally
        {
            Drop(entry.CharacterId);
        }
    }
}

/// <summary>What the storage did with one Campaign battle's record.</summary>
internal enum CampaignRecordOutcome
{
    Saved,

    /// <summary>Its key was applied before: nothing changed.</summary>
    AlreadySaved,

    /// <summary>In the result journal after its fsync; the storage applies it once it answers.</summary>
    Journaled,

    /// <summary>Refused for good by the storage and written whole to the rejected file; it is never counted.</summary>
    Refused,
}
