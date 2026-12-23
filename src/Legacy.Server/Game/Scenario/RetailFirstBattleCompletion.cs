using Legacy.Server.Diagnostics;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game.Scenario;

/// <summary>The stored First Battle completion under testing.progression retail, from the record and not from the session.</summary>
internal static class RetailFirstBattleCompletion
{
    /// <summary>
    /// Stores the completion for the session's character when its record is past the First Battle and the flag is unset; true when it was
    /// stored now.
    /// </summary>
    internal static bool TryStore(GameSessionContext session, IGameRepository repository)
    {
        if (session.AccountId <= 0 || session.CharacterId <= 0 ||
            repository.GetCharacter(session.AccountId, session.CharacterId) is not { FirstBattleCompleted: false } ||
            !FirstBattleReport.PastFirstBattle(repository, session))
            return false;
        try
        {
            if (repository.MarkFirstBattleCompleted(session.AccountId, session.CharacterId) is not { FirstBattleCompleted: true })
                return false;
            ConsoleLog.Info($"Game[{session.ConnectionId}] first battle of character {session.CharacterId} past its end (retail): " +
                "completion stored at the House Exit from the record (Stage Report573 or later).");
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ConsoleLog.Warning($"Game[{session.ConnectionId}] first battle completion not saved ({exception.GetType().Name}); " +
                "it is retried at the next House Exit.");
            return false;
        }
    }
}
