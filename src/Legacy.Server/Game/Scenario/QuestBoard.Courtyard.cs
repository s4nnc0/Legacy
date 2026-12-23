using Legacy.Server.Persistence;
using Legacy.Server.World;

namespace Legacy.Server.Game.Scenario;

public static partial class QuestBoard
{
    /// <summary>The name of this row of held scripts (<see cref="ScriptCompletions.RegisterHeld"/>).</summary>
    public const string CourtyardRows = "courtyard quests (held)";

    /// <summary>
    /// The held row of the Courtyard quests' offer and Continue; null when the selector is not one of theirs or its value opens no room.
    /// </summary>
    internal static IReadOnlyList<byte[]>? CourtyardCompletion(GameSessionContext session, IGameRepository repository, WorldSnapshot world,
        uint sequence, int value, int selector)
    {
        if (!Configuration.ProgressionRules.Retail || !States.TryGetValue(session, out var state))
            return null;
        Pending? pending;
        OpenList? list;
        lock (state.Gate)
        {
            pending = state.Script;
            list = state.List;
        }
        if (pending is null || pending.Selector != selector || pending.Kind is not (ScriptKind.Offer or ScriptKind.Continue) ||
            !CourtyardQuests.TryGet(pending.Quest, out var row))
            return null;
        var opens = pending.Kind == ScriptKind.Offer ? value == row.YesValue : value == row.ContinueValue;
        if (!opens)
            return null;
        lock (state.Gate)
        {
            if (!ReferenceEquals(state.Script, pending))
                return null;
            state.Script = null;
        }
        if (pending.Kind == ScriptKind.Offer)
        {
            var accepted = AcceptCourtyard(session, repository, row, pending);
            if (accepted is not null)
            {
                Warn(session, $"1114 (seq {sequence}) of {selector} value {value}: {accepted}");
                return CourtyardQuestRoom.Back(session, world, repository, pending.Scene) is { } back ? [back] : [];
            }
        }
        var entity = list is not null && list.Scene == pending.Scene && list.Giver == row.Giver ? list.Target : 0;
        var stop = CourtyardQuestRoom.Stage(session, repository, world, row, entity, pending.Scene, out var transition);
        if (stop is null)
        {
            Log(session, $"1114 (seq {sequence}) of {selector} value {value}: quest {row.Id} {(pending.Kind == ScriptKind.Offer ? "accepted" : "continued")}; " +
                "[1114 {seq, 1}][680B] into its QUEST room in one frame.");
            return [transition];
        }
        if (CourtyardQuestRoom.Back(session, world, repository, pending.Scene) is { } released)
        {
            Warn(session, $"1114 (seq {sequence}) of {selector}: the QUEST room of quest {row.Id} was not staged ({stop}); 680B back to the Courtyard, the quest Accepted");
            return [released];
        }
        Warn(session, $"1114 (seq {sequence}) of {selector}: the QUEST room of quest {row.Id} was not staged ({stop}) and no way back; answered {{seq, 1}}");
        return [];
    }

    /// <summary>
    /// Yes of a Courtyard quest's offer: Accepted in one save under the offer's conditions; null when applied, else why not.
    /// </summary>
    private static string? AcceptCourtyard(GameSessionContext session, IGameRepository repository, CourtyardQuests.Quest row, Pending pending)
    {
        if (QuestProgressStore.Of(repository) is not { } quests || CharacterOf(session, repository) is not { } identity ||
            !QuestCatalog.TryGet(row.Id, out var quest))
            return "no records, nothing accepted";
        try
        {
            var now = Clock();
            var accepted = quests.TryAcceptOffer(identity, quest.Id, now, pending.Client, progress => QuestRules.Offerable(progress, quest, now));
            return accepted.Outcome == QuestChangeOutcome.Applied ? null : $"Yes: quest {quest.Id} not accepted ({accepted.Outcome})";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return $"the storage failed ({exception.GetType().Name}): nothing accepted";
        }
    }
}
