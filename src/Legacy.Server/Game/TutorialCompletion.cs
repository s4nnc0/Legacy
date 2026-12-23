using System.Buffers.Binary;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;
using Legacy.Server.World;

namespace Legacy.Server.Game;

/// <summary>Keeps a won first battle.</summary>
public static class TutorialCompletion
{
    public static GameProtocolResult Apply(GameSessionContext session, ReadOnlySpan<byte> request, GameProtocolResult response,
        WorldSnapshot world, IGameRepository repository)
    {
        if (request.Length != 10 || response.Frames.Count == 0 || session.AccountId <= 0 || session.CharacterId <= 0 ||
            (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(request) != GameOpcode.SceneInteraction ||
            session.PendingSceneKey == 0 || session.PendingSceneKey == session.CurrentSceneKey ||
            !world.TryGetScene(session.CurrentSceneKey, out var source) || source.Kind != SceneKind.House)
            return response;
        // testing.progression retail: a House Exit past the First Battle's end stores the completion also when this session never saw its
        // Results (Game.Scenario.RetailFirstBattleCompletion).
        if (Legacy.Server.Configuration.ProgressionRules.Retail && Legacy.Server.Game.Scenario.RetailFirstBattleCompletion.TryStore(session, repository)) return response;
        var results = session.FirstBattleResults;
        if (results.Phase is not (FirstBattleResultsPhase.HouseTransitionStaged or FirstBattleResultsPhase.ReturnedToHouse) ||
            results.CharacterId != session.CharacterId ||
            results.Result is not { Outcome: TutorialAttemptOutcome.Victory } result ||
            result.AccountId != session.AccountId || result.CharacterId != session.CharacterId)
            return response;
        var character = repository.GetCharacter(session.AccountId, session.CharacterId);
        if (character is null || character.FirstBattleCompleted)
            return response;
        try
        {
            if (repository.MarkFirstBattleCompleted(session.AccountId, session.CharacterId) is { FirstBattleCompleted: true })
                ConsoleLog.Info($"Game[{session.ConnectionId}] first battle won by character {session.CharacterId} " +
                    $"({result.KnockoutCount} KOs): completion stored at the House Exit; the introduction is not armed again.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ConsoleLog.Warning($"Game[{session.ConnectionId}] first battle completion not saved ({exception.GetType().Name}); " +
                "it is retried at the next House Exit of this session.");
        }
        return response;
    }
}
