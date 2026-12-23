using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Login;
using Legacy.Server.Persistence;
using Legacy.Server.World;

namespace Legacy.Server.Game.Scenario;

internal static class CourtyardQuestRoom
{
    private static volatile bool s_registered;

    /// <summary>
    /// The held rows in their order, registered explicitly (not only when none is): the tutorial's direct way first (574 / 545 / 546, its
    /// clicks), then the Courtyard quests.
    /// </summary>
    internal static void RegisterRows()
    {
        if (s_registered)
            return;
        ScriptCompletions.RegisterHeld(QuestRoomSession.ScriptRows,
            (who, store, scenes, number, given, script) => QuestRoomSession.Completion(who, store, scenes, number, given, script));
        ScriptCompletions.RegisterHeld(QuestBoard.CourtyardRows,
            (who, store, scenes, number, given, script) => QuestBoard.CourtyardCompletion(who, store, scenes, number, given, script));
        s_registered = true;
    }

    internal static string? Stage(GameSessionContext session, IGameRepository repository, WorldSnapshot world, CourtyardQuests.Quest quest,
        int entity, int scene, out byte[] transition)
    {
        transition = [];
        if (session.PendingSceneKey != 0 || session.CurrentSceneKey != scene)
            return $"the character left 0x{scene:X8}";
        if (!CityCourtyard.TryGetCity(scene, out var city) || city.CourtyardKey != scene)
            return $"0x{scene:X8} is no Courtyard";
        if (entity == 0 || !CityNpcRoster.TryFind(session, scene, entity, out var npc) || npc.RoleCode != CityCourtyard.InstructorRole)
            return "no Instructor of the list";
        if (session.FirstBattle.Phase != FirstBattlePhase.None)
            return $"a room is held ({session.FirstBattle.Phase})";
        if (ProgressOf(repository, session) is not { } progress ||
            !progress.ActiveQuests.Any(active => active.QuestId == quest.Id && active.State == QuestState.Accepted))
            return $"quest {quest.Id} is not Accepted";
        // A battle of tower bases only with its towers where the client builds them; the quest stays Accepted (Abandon works).
        if (!CourtyardQuests.Playable(quest.Id))
            return $"quest {quest.Id}: {Battle.Scenario.CourtyardTowers.Refusal(quest.Id)}";
        if (!world.TryGetScene(FirstBattleWireCodec.PreparationSceneKey, out var preparation) || preparation.Kind != SceneKind.QuestRoom)
            return "no QUEST room scene";
        if (session.LoginToken.Length != LoginTicketRegistry.TokenLength)
            return "no login token for the Battle handoff";
        var character = session.CharacterId;
        var room = session.FirstBattle;
        room.Issue(character, scene, entity);
        if (!room.TryOffer(character, scene, entity) || !room.TryAccept(character, scene, entity, out var handle) || handle <= 0 ||
            !room.TryFinalize(character, scene, entity, handle) || !room.TryCompleteDialogue(character, scene))
        {
            room.Reset();
            return "the room state refused the staging";
        }
        QuestRoomSession.Adopt(session, new QuestRoomSession.Room(character, scene, entity, handle, quest.Row));
        CityNpcMenus.Forget(session);
        session.Lieutenants.ClearFarewell();
        session.ClickMenuOpen = false;
        session.PendingSceneKey = preparation.Key;
        session.PendingSpawn = preparation.Spawn;
        transition = GameWireCodec.BuildSceneTransition(preparation);
        ConsoleLog.Info($"Game[{session.ConnectionId}] Instructor (retail): QUEST room {handle} of quest {quest.Id} (map {quest.Row.Map}, " +
            $"{quest.Row.TimeLimitSeconds / 60}:{quest.Row.TimeLimitSeconds % 60:00}), 680B 0x{preparation.Key:X8} in the frame of the 1114.");
        return null;
    }

    /// <summary>
    /// The 680B into the Courtyard <paramref name="scene"/> at its arrival (the scene the character is in, nothing pending); null
    /// otherwise.
    /// </summary>
    internal static byte[]? Back(GameSessionContext session, WorldSnapshot world, IGameRepository repository, int scene)
    {
        if (session.PendingSceneKey != 0 || session.CurrentSceneKey != scene ||
            repository.GetCharacter(session.AccountId, session.CharacterId) is not { } character ||
            !CourtyardRuler.TryCourtyard(world, character.Force, out var courtyard, out var arrival) || courtyard.Key != scene)
            return null;
        CityNpcMenus.Forget(session);
        session.Lieutenants.ClearFarewell();
        session.ClickMenuOpen = false;
        session.PendingSceneKey = courtyard.Key;
        session.PendingSpawn = arrival;
        return GameWireCodec.BuildSceneTransition(courtyard);
    }

    private static CharacterProgress? ProgressOf(IGameRepository repository, GameSessionContext session)
    {
        try
        {
            return CharacterProgressStore.Of(repository)?.GetProgress(session.AccountId, session.CharacterId);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
