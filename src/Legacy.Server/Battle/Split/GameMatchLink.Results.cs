using System.Text.Json;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Game;
using Legacy.Server.Persistence;
using Legacy.Server.Persistence.Gateway;

namespace Legacy.Server.Battle.Split;

/// <summary>The end of a placed match in the town.</summary>
internal sealed partial class GameMatchLink
{
    /// <summary>Another town epoch's seats arm under this admission (connection 1, generation 1): every newer launch is above it.</summary>
    private const long ForeignConnection = 1, ForeignGeneration = 1;

    private long _armed, _notArmed, _staleCampaign;

    /// <summary>
    /// A result the storage's checks refused that could not be written: one line a minute (it is sent again every resendMs).
    /// </summary>
    private readonly FaultLineBudget _unwritten = new(1, TimeSpan.FromMinutes(1));

    /// <summary>Seats armed (Results lease, pending Results, presence, stand-in).</summary>
    public long SeatsArmed => Interlocked.Read(ref _armed);

    /// <summary>Seats whose Results lease could not be taken.</summary>
    public long SeatsNotArmed => Interlocked.Read(ref _notArmed);

    /// <summary>Stale Campaign pending Results an Arena arming ended (campaignResults boundToReturn).</summary>
    public long StaleCampaignEnded => Interlocked.Read(ref _staleCampaign);

    public bool[] Arm(MatchFinishedMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        Settle.ResultReceived(message.MatchId);
        var foreign = message.GameEpoch != Epoch;
        var rows = message.Rows.Select(LinkMatchMap.ToRow).ToArray();
        var flags = new bool[message.Arms.Length];
        var missed = new List<int>();
        var ended = new List<(int Character, CampaignBattleResult Stale)>();
        var window = Settings.PresenceWindow(ArenaResultsPresence.JoinWindow);
        for (var index = 0; index < message.Arms.Length; index++)
        {
            var arm = message.Arms[index];
            var admission = LinkMatchMap.ToAdmission(arm.Admission);
            if (foreign)
                admission = admission with { SourceConnectionId = ForeignConnection, Generation = ForeignGeneration };
            // Everything read from the message first: a lease is never taken for a seat whose Results cannot follow it.
            var seat = LinkMatchMap.ToSeatResult(message.MatchId, arm.Result, rows);
            var address = LinkMatchMap.AddressOf(arm.Address);
            if (!_returns.TryArmResults(admission, arm.Token, address, Settings.ResultsLease))
            {
                missed.Add(admission.CharacterId);
                continue;
            }
            ArenaBattleResults.Arm(seat);
            ArenaResultsPresence.Expect(seat, window);
            var matchId = message.MatchId;
            var battleEpoch = message.BattleEpoch;
            var accountId = admission.AccountId;
            var characterId = admission.CharacterId;
            Proxies.Register(matchId, characterId, () => Returned(matchId, battleEpoch, accountId, characterId));
            if (PveRules.Results == CampaignResultsTestingRule.BoundToReturn &&
                CampaignBattleResults.TryTake(accountId, characterId, out var stale))
                ended.Add((characterId, stale));
            flags[index] = true;
        }
        Interlocked.Add(ref _armed, flags.Count(item => item));
        Interlocked.Add(ref _notArmed, missed.Count);
        Interlocked.Add(ref _staleCampaign, ended.Count);
        var after = Environment.TickCount64 - message.FinishedTick;
        ConsoleLog.Info($"Battle link (town): match {message.MatchId} armed {flags.Count(item => item)} of {flags.Length} Results " +
            $"return(s) {after} ms after its end{(foreign ? " (a match of an earlier town process)" : "")}.");
        foreach (var character in missed)
            ConsoleLog.Warning($"Arena match {message.MatchId}: the Results return of character {character} could not be armed.");
        foreach (var (character, stale) in ended)
            ConsoleLog.Warning($"Campaign results: the pending Campaign Results of character {character} (campaign {stale.Campaign}, " +
                $"{stale.Outcome}) ended: Arena match {message.MatchId} ended after it and holds the Results return now (campaignResults " +
                "boundToReturn).");
        return flags;
    }

    /// <summary>The stand-in of a seat closes: its player logged in to Results here, so the Battle process closes the seat.</summary>
    private void Returned(Guid matchId, Guid battleEpoch, int accountId, int characterId)
    {
        SendingHook?.Invoke();
        LinkMatchSend.ReturnedToGame(_client, new ReturnedToGameMessage(matchId, battleEpoch, accountId, characterId),
            Settings.ReturnedLife);
        ConsoleLog.Info($"Game: character {characterId} returned from match {matchId} to the Game server; the Battle process " +
            "closes its seat.");
    }

    public void Submit(MatchFinishedMessage message, Action<string> durable)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(durable);
        Settle.ResultReceived(message.MatchId);
        var characters = CharactersOf(message.Result);
        Settle.Arrived(characters);
        if (_client.Results.TryWrite(() => SubmitHere(message, characters, durable)))
            return;
        Settle.HandedOver(characters);
        Interlocked.Increment(ref _resultsRefused);
        _lines.Warn("results-full", $"Battle link (town): the results queue is full ({_client.Results.Capacity}); match " +
            $"{message.MatchId} is not taken now (the Battle process sends it again).");
    }

    /// <summary>
    /// On the results thread: the result to the storage, its answer to Durable; a result its checks refuse to the rejected file.
    /// </summary>
    private void SubmitHere(MatchFinishedMessage message, int[] characters, Action<string> durable)
    {
        try
        {
            BattleResult result;
            try
            {
                result = LinkMatchMap.ToResult(message.Result!);
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidCastException or NullReferenceException)
            {
                Reject(message, null, exception, durable);
                return;
            }
            try
            {
                _gateway.Submit(result, Roll, outcome => Durable(message.MatchId, outcome, durable));
            }
            catch (ArgumentException exception)
            {
                Reject(message, result, exception, durable);
            }
        }
        finally
        {
            Settle.HandedOver(characters);
        }
    }

    private static int Roll(int bound) => Random.Shared.Next(bound);

    private static void Durable(Guid matchId, BattleResultOutcome? outcome, Action<string> durable)
    {
        var journaled = ReferenceEquals(outcome, BattleResults.Journaled);
        var word = outcome is null ? LinkWords.Refused
            : journaled ? LinkWords.Journaled
            : outcome.Applied ? LinkWords.Saved
            : LinkWords.AlreadySaved;
        if (outcome is not null && !journaled)
        {
            ConsoleLog.Info($"Arena match {matchId}: records {(outcome.Applied ? "saved" : "already saved")} (from the Battle process).");
            foreach (var item in outcome.Wear)
                ConsoleLog.Info($"Arena match {matchId}: weapon wear, character {item.Entry.CharacterId} copy {item.Entry.WeaponInstanceId} " +
                    $"(level {item.Entry.Level}, {item.Entry.Players} players): {item.Note}.");
        }
        durable(word);
    }

    /// <summary>
    /// A result the storage's checks refuse: written whole (beside the journal with its fsync, else one stderr line), one error line,
    /// Durable{refused}.
    /// </summary>
    private void Reject(MatchFinishedMessage message, BattleResult? result, Exception error, Action<string> durable)
    {
        string where;
        try
        {
            where = result is not null && _journal is { } journal
                ? journal.WriteRejected(result, FirstLine(error))
                : WriteRejectedLine(result is not null ? JsonSerializer.Serialize(result) : JsonSerializer.Serialize(message.Result,
                    LinkMatchJsonContext.Default.LinkBattleResult));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            if (_unwritten.Admit($"Arena match {message.MatchId}: the result of the Battle process was refused by the storage's checks " +
                    $"and could not be written ({exception.GetType().Name}); it stays in the Battle process.") is { } line)
                ConsoleLog.Error(line);
            return;
        }
        ConsoleLog.Error($"Arena match {message.MatchId}: the result of the Battle process was refused by the storage's checks " +
            $"({error.GetType().Name}: {FirstLine(error)}); written to {where}.");
        durable(LinkWords.Refused);
    }

    private static string WriteRejectedLine(string json)
    {
        var output = PersistenceGateway.RejectedOutput ?? Console.Error;
        output.WriteLine(PersistenceGateway.RejectedPrefix + json);
        output.Flush();
        return "stderr as one 'persistence-rejected' JSON line";
    }

    private static string FirstLine(Exception exception) => exception.Message.Split('\n')[0].Trim();

    /// <summary>The characters a result names (its receipt's participants and the owners of the copies it wears).</summary>
    internal static int[] CharactersOf(LinkBattleResult? result) =>
        (result?.Receipt?.Participants ?? []).Where(item => item is not null).Select(item => item.CharacterId)
            .Concat((result?.Wear ?? []).Where(item => item is not null).Select(item => item.CharacterId))
            .Where(item => item > 0).Distinct().ToArray();
}
