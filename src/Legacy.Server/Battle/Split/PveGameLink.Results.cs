using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Game;
using Legacy.Server.Persistence;
using Legacy.Server.Persistence.Gateway;

namespace Legacy.Server.Battle.Split;

/// <summary>The end of a placed Campaign battle in the town.</summary>
internal sealed partial class PveGameLink
{
    /// <summary>
    /// Another town epoch's battles arm under this admission (connection 1, generation 1): every newer launch is above it.
    /// </summary>
    private const long ForeignConnection = 1, ForeignGeneration = 1;

    /// <summary>The launches whose front was counted (one per launch, also when the message comes again much later).</summary>
    private readonly LinkTtlCache<Guid, bool> _fronts = new(TimeSpan.FromHours(1), 65_536);

    private long _armed, _notArmed, _resultsRefused, _staleArena;

    /// <summary>Results returns armed (lease, pending Results, stand-in).</summary>
    public long ResultsArmed => Interlocked.Read(ref _armed);

    /// <summary>Results returns whose lease could not be taken.</summary>
    public long ResultsNotArmed => Interlocked.Read(ref _notArmed);

    /// <summary>Records the results queue could not take (the Battle process sends them again).</summary>
    public long ResultsRefused => Interlocked.Read(ref _resultsRefused);

    /// <summary>Stale Arena pending Results a Campaign arming ended (campaignResults boundToReturn).</summary>
    public long StaleArenaEnded => Interlocked.Read(ref _staleArena);

    public bool Arm(SoloFinishedMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var arm = message.Arm ?? throw new InvalidDataException("A live SoloFinished carries its arming.");
        var foreign = message.GameEpoch != Epoch;
        var admission = LinkMatchMap.ToAdmission(arm.Admission);
        if (foreign)
            admission = admission with { SourceConnectionId = ForeignConnection, Generation = ForeignGeneration };
        // Everything read from the message first: a lease is never taken for a battle whose Results cannot follow it.
        var result = LinkPveMap.ToResult(message.Result);
        var address = LinkMatchMap.AddressOf(arm.Address);
        if (!_returns.TryArmResults(admission, arm.Token, address, PveGameSettings.ResultsLease))
        {
            Interlocked.Increment(ref _notArmed);
            ConsoleLog.Warning($"Campaign battle {message.LaunchId}: the Results return of character {admission.CharacterId} could not be armed.");
            return false;
        }
        CampaignBattleResults.Arm(result);
        var launchId = message.LaunchId;
        var battleEpoch = message.BattleEpoch;
        var accountId = admission.AccountId;
        var characterId = admission.CharacterId;
        Proxies.Register(launchId, characterId, () => Returned(launchId, battleEpoch, accountId, characterId));
        ArenaBattleResult? stale = null;
        if (PveRules.Results == CampaignResultsTestingRule.BoundToReturn && ArenaBattleResults.TryTake(accountId, characterId, out var taken))
            stale = taken;
        Interlocked.Increment(ref _armed);
        ConsoleLog.Info($"Battle link (town): Campaign battle {launchId} armed the Results return of character {characterId} " +
            $"{Environment.TickCount64 - message.FinishedTick} ms after its end ({result.Outcome}, K.O.s {result.KnockoutCount}, honor " +
            $"{result.Honor}){(foreign ? " (a battle of an earlier town process)" : "")}.");
        if (stale is not null)
        {
            Interlocked.Increment(ref _staleArena);
            ConsoleLog.Warning($"Campaign results: the pending Results of match {stale.MatchId} for character {characterId} ended: " +
                $"Campaign battle {launchId} ended after it and holds the Results return now (campaignResults boundToReturn).");
        }
        return true;
    }

    /// <summary>
    /// The stand-in of a Battle connection closes: its player logged in to Results here, so the Battle process closes it.
    /// </summary>
    private void Returned(Guid launchId, Guid battleEpoch, int accountId, int characterId)
    {
        SendingHook?.Invoke();
        LinkPveSend.Returned(_client, new SoloReturnedMessage(launchId, battleEpoch, accountId, characterId), Settings.ReturnedLife);
        ConsoleLog.Info($"Game: character {characterId} returned from Campaign battle {launchId} to the Game server; the Battle process " +
            "closes its connection.");
    }

    public void Front(SoloFinishedMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (_fronts.TryGet(message.LaunchId, out _))
            return;
        _fronts.Set(message.LaunchId, true);
        var front = message.Front ?? throw new InvalidDataException("A SoloFinished carries its front.");
        CampaignFrontProgress.Record(front.Campaign, front.Front, front.Side, front.Victory, front.Defeat, front.Knockouts);
    }

    public ushort SpiritOf(SoloFinishedMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var launch = LaunchOf(message.LaunchId);
        return SpiritCampaign.TownSpiritOf(message, launch?.CharacterId ?? 0, launch?.Plan);
    }

    public void Submit(SoloFinishedMessage message, Action<string> durable)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(durable);
        var entry = LinkPveMap.ToEntry(message.Entry ?? throw new InvalidDataException("A SoloFinished carries its record."));
        // testing.spirits campaign: the Spirit the town computed itself (the routes compared the reward with it).
        if (!LinkPveLimits.NoReward(message.Rewards)) entry = entry with { Spirit = SpiritOf(message) };
        var launchId = message.LaunchId;
        if (_client.Results.TryWrite(() => SubmitHere(launchId, entry, durable)))
            return;
        Interlocked.Increment(ref _resultsRefused);
        _lines.Warn("results-full", $"Battle link (town): the results queue is full ({_client.Results.Capacity}); Campaign battle " +
            $"{launchId} is not taken now (the Battle process sends it again).");
    }

    /// <summary>On the results thread: the record to the storage, its answer to SoloDurable.</summary>
    private void SubmitHere(Guid launchId, CampaignBattleEntry entry, Action<string> durable)
    {
        CampaignRecordOutcome outcome;
        try
        {
            outcome = _record(entry);
        }
        catch (IOException exception)
        {
            _lines.Warn("record-io", $"Campaign battle {launchId}: the record of character {entry.CharacterId} is not taken now " +
                $"({exception.GetType().Name}); the Battle process sends it again.");
            return;
        }
        catch (ArgumentException exception)
        {
            ConsoleLog.Error($"Campaign battle {launchId}: the record of character {entry.CharacterId} (battle {entry.BattleKey}) was refused " +
                $"by the storage's checks ({exception.Message.Split('\n')[0].Trim()}); it is not counted.");
            durable(LinkWords.Refused);
            return;
        }
        if (outcome == CampaignRecordOutcome.Saved || outcome == CampaignRecordOutcome.AlreadySaved)
            ConsoleLog.Info($"Campaign battle {launchId}: record of character {entry.CharacterId} " +
                $"{(outcome == CampaignRecordOutcome.Saved ? "saved" : "already saved")} (from the Battle process).");
        durable(outcome switch
        {
            CampaignRecordOutcome.Saved => LinkWords.Saved,
            CampaignRecordOutcome.AlreadySaved => LinkWords.AlreadySaved,
            CampaignRecordOutcome.Journaled => LinkWords.Journaled,
            _ => LinkWords.Refused,
        });
    }
}
