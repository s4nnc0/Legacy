using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Login;
using Legacy.Server.Persistence;
using Legacy.Server.World;

namespace Legacy.Server.Game.Scenario;

public static class QuestRoomSession
{
    /// <summary>The name of this step's row of held scripts (<see cref="ScriptCompletions.RegisterHeld"/>).</summary>
    public const string ScriptRows = "quest rooms (direct way)";

    /// <summary>A route of the Instructor's click: the record's condition and the battle whose entry script it starts.</summary>
    public sealed record Route(string Name, Func<CharacterProgress, bool> When, QuestBattleTable.Row Battle);

    /// <summary>The click's routes in their order; a click no route takes keeps the Instructor's menu [Training, Quest].</summary>
    public static IReadOnlyList<Route> Routes { get; } =
    [
        new("Flasks574 + 574 Accepted -> 5740202", progress => progress.Stage == ScenarioStage.Flasks574 &&
            progress.ActiveQuests.Any(quest => quest.QuestId == QuestBattleTable.Flasks.Task && quest.State == QuestState.Accepted),
            QuestBattleTable.Flasks),
        new("Base545 + 545 Accepted -> 5450202", progress => progress.Stage == ScenarioStage.Base545 &&
            progress.ActiveQuests.Any(quest => quest.QuestId == QuestBattleTable.Bases.Task && quest.State == QuestState.Accepted),
            QuestBattleTable.Bases),
        new("Items546 + 546 None -> 5460102", progress => progress.Stage == ScenarioStage.Items546 && progress.ItemsLesson == ItemsLessonState.None,
            QuestBattleTable.Items),
    ];

    /// <summary>The script the click started and where (the Instructor's entity and the Courtyard).</summary>
    private sealed record Click(int Character, int Scene, int Entity, int Selector, QuestBattleTable.Row Battle);

    /// <summary>The room of a session (its task and its First Battle handle).</summary>
    internal sealed record Room(int Character, int Scene, int Entity, int Handle, QuestBattleTable.Row Battle);

    private static readonly ConditionalWeakTable<GameSessionContext, Click> Clicks = new();
    private static readonly ConditionalWeakTable<GameSessionContext, Room> Rooms = new();

    /// <summary>
    /// A room staged on another way (the Clerk's Execute Quest, <see cref="CityQuestRoom"/>): its descriptor, Confirm and Close are this
    /// type's.
    /// </summary>
    internal static void Adopt(GameSessionContext session, Room room)
    {
        ArgumentNullException.ThrowIfNull(room);
        Clicks.Remove(session);
        Rooms.AddOrUpdate(session, room);
    }

    /// <summary>
    /// Whether the first C2S 080B of a staged room is answered with the room's descriptor for <paramref name="handle"/>: always, the handle
    /// is the client's 0 or the last room's.
    /// </summary>
    public static bool AdmitsFirstDescriptor(int handle) => true;

    // ---- the click

    /// <summary>C2S 0A0F on the Courtyard's Instructor (10 bytes: seq, entity) taken by a route; anything else is not taken.</summary>
    public static bool TryProcess(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world, IGameRepository repository,
        out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (packet.Length != 10 || BinaryPrimitives.ReadUInt16BigEndian(packet) != (ushort)GameOpcode.NpcInteraction ||
            session.AccountId <= 0 || session.CharacterId <= 0 || session.PendingSceneKey != 0)
            return false;
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        var entity = BinaryPrimitives.ReadInt32BigEndian(packet[6..]);
        var scene = session.CurrentSceneKey;
        if (!CityCourtyard.TryGetCity(scene, out var city) || city.CourtyardKey != scene ||
            !CityNpcRoster.TryFind(session, scene, entity, out var npc) || npc.RoleCode != CityCourtyard.InstructorRole ||
            session.OutstandingClientScript is not null || session.ClickMenuOpen || session.PendingFarewellRemoval != 0 ||
            session.Lieutenants.FarewellEntityId != 0 || session.FirstBattle.Phase != FirstBattlePhase.None)
            return false;
        var character = repository.GetCharacter(session.AccountId, session.CharacterId);
        if (character is null || !CourtyardRuler.TryCourtyard(world, character.Force, out var courtyard, out _) || courtyard.Key != scene ||
            ProgressOf(repository, session) is not { DojoEnrolled: true } progress ||
            Routes.FirstOrDefault(route => route.When(progress)) is not { } taken)
            return false;
        CityNpcMenus.Forget(session);
        var selector = taken.Battle.EntryScript;
        session.OutstandingClientScript = selector;
        session.StartedClientScripts.Add(selector);
        Clicks.AddOrUpdate(session, new Click(character.Id, scene, npc.EntityId, selector, taken.Battle));
        var packets = new List<byte[]> { GameWireCodec.BuildNpcInteractionCompletion(sequence, npc.EntityId) };
        if (CityNpcPopulation.TurnToward(session, scene, npc) is { } turn)
            packets.Add(turn);
        packets.Add(BuildEntryStart(selector, npc.EntityId));
        ConsoleLog.Info($"Game[{session.ConnectionId}] Instructor (retail): {taken.Name}: script {selector}, the Instructor 0x{npc.EntityId:X8} in slot 0, the player in slot 1.");
        result = GameProtocolResult.Aggregate([.. packets]);
        return true;
    }

    /// <summary>S2C 7602 of an entry script: the Instructor in slot 0 and the player 0x100 (class 0) in slot 1.</summary>
    public static byte[] BuildEntryStart(int selector, int instructor)
    {
        if (selector <= 0 || (instructor & unchecked((int)0xFF000000)) != 0x01000000)
            throw new ArgumentOutOfRangeException(nameof(instructor));
        var block = new List<byte> { 0x01, 0x01, 0x00 };
        block.AddRange(ClientScriptArguments.EncodeUnsigned((uint)instructor & 0xFFFFFF));
        block.AddRange(ClientScriptArguments.BuildEntity(1, GameWireCodec.PlayerEntityId));
        var packet = new byte[8 + block.Count];
        BinaryPrimitives.WriteUInt16BigEndian(packet, (ushort)GameOpcode.StartClientScript);
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(2), selector);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(6), checked((ushort)block.Count));
        block.CopyTo(packet, 8);
        return packet;
    }

    // ---- the script's end (1114)

    /// <summary>The row of held scripts (<see cref="ScriptCompletions.HeldRow"/>) of the entry scripts this type started.</summary>
    public static IReadOnlyList<byte[]>? Completion(GameSessionContext session, IGameRepository repository, WorldSnapshot world,
        uint sequence, int value, int selector)
    {
        if (!Clicks.TryGetValue(session, out var click) || click.Selector != selector || click.Character != session.CharacterId)
            return null;
        Clicks.Remove(session);
        var battle = click.Battle;
        if (value != battle.EntryValue)
        {
            ConsoleLog.Info($"Game[{session.ConnectionId}] Instructor (retail): 1114 of {selector} with {value} (not {battle.EntryValue}): no room.");
            if (Back(session, world, repository, click) is { } released) return [released];
            return [];
        }
        var stop = Stage(session, repository, world, click, out var transition);
        if (stop is null)
            return [transition];
        if (battle.FailScript == 0)
        {
            if (Back(session, world, repository, click) is { } back)
            {
                ConsoleLog.Warning($"Game[{session.ConnectionId}] Instructor (retail): the QUEST room of {battle.Task} was not staged ({stop}); 680B back to 0x{click.Scene:X8}.");
                return [back];
            }
            ConsoleLog.Warning($"Game[{session.ConnectionId}] Instructor (retail): the QUEST room of {battle.Task} was not staged ({stop}); no fail script.");
            return [];
        }
        if (Back(session, world, repository, click) is { } back574)
        {
            ConsoleLog.Warning($"Game[{session.ConnectionId}] Instructor (retail): the QUEST room of {battle.Task} was not staged ({stop}); 680B back to 0x{click.Scene:X8}.");
            return [back574];
        }
        // The held conversation is closed by the task's fail script, its 1114 the processor's own.
        session.OutstandingClientScript = battle.FailScript;
        session.StartedClientScripts.Add(battle.FailScript);
        ConsoleLog.Warning($"Game[{session.ConnectionId}] Instructor (retail): the QUEST room of {battle.Task} was not staged ({stop}); script {battle.FailScript}.");
        return [GameWireCodec.BuildClientScriptStart(battle.FailScript)];
    }

    /// <summary>
    /// The 680B into the click's Courtyard at its arrival (the scene the character is in, nothing pending); null otherwise.
    /// </summary>
    private static byte[]? Back(GameSessionContext session, WorldSnapshot world, IGameRepository repository, Click click)
    {
        if (session.PendingSceneKey != 0 || session.CurrentSceneKey != click.Scene ||
            repository.GetCharacter(session.AccountId, click.Character) is not { } character ||
            !CourtyardRuler.TryCourtyard(world, character.Force, out var courtyard, out var arrival) || courtyard.Key != click.Scene)
            return null;
        session.Lieutenants.ClearFarewell();
        session.ClickMenuOpen = false;
        session.PendingSceneKey = courtyard.Key;
        session.PendingSpawn = arrival;
        return GameWireCodec.BuildSceneTransition(courtyard);
    }

    private static string? Stage(GameSessionContext session, IGameRepository repository, WorldSnapshot world, Click click, out byte[] transition)
    {
        transition = [];
        var battle = click.Battle;
        if (session.PendingSceneKey != 0 || session.CurrentSceneKey != click.Scene)
            return $"the character left 0x{click.Scene:X8}";
        if (session.FirstBattle.Phase != FirstBattlePhase.None)
            return $"a room is held ({session.FirstBattle.Phase})";
        if (ProgressOf(repository, session) is not { } progress || !Routes.Any(route => route.Battle == battle && route.When(progress)))
            return "the record no longer takes the route";
        if (!world.TryGetScene(FirstBattleWireCodec.PreparationSceneKey, out var preparation) || preparation.Kind != SceneKind.QuestRoom)
            return "no QUEST room scene";
        if (session.LoginToken.Length != LoginTicketRegistry.TokenLength)
            return "no login token for the Battle handoff";
        var room = session.FirstBattle;
        room.Issue(click.Character, click.Scene, click.Entity);
        if (!room.TryOffer(click.Character, click.Scene, click.Entity) ||
            !room.TryAccept(click.Character, click.Scene, click.Entity, out var handle) ||
            !room.TryFinalize(click.Character, click.Scene, click.Entity, handle) ||
            !room.TryCompleteDialogue(click.Character, click.Scene))
        {
            room.Reset();
            return "the room state refused the staging";
        }
        Rooms.AddOrUpdate(session, new Room(click.Character, click.Scene, click.Entity, handle, battle));
        session.Lieutenants.ClearFarewell();
        session.ClickMenuOpen = false;
        session.PendingSceneKey = preparation.Key;
        session.PendingSpawn = preparation.Spawn;
        transition = GameWireCodec.BuildSceneTransition(preparation);
        ConsoleLog.Info($"Game[{session.ConnectionId}] Instructor (retail): 1114 of {click.Selector}: QUEST room {handle} of quest {battle.Task} " +
            $"(map {battle.Map}, {battle.TimeLimitSeconds / 60}:{battle.TimeLimitSeconds % 60:00}), 680B 0x{preparation.Key:X8} in the same frame.");
        return null;
    }

    /// <summary>
    /// The processor's answers in a room of this type: 080B (the first, the task's descriptor), 080D (the way back); a login forgets it.
    /// </summary>
    public static GameProtocolResult Apply(GameSessionContext session, ReadOnlySpan<byte> request, GameProtocolResult response,
        WorldSnapshot world, IGameRepository repository)
    {
        if (request.Length < 2)
            return response;
        var opcode = (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(request);
        if (opcode == GameOpcode.Login)
        {
            // A new Game login of the character: a battle armed by an earlier connection's Confirm is never taken now.
            if (session.CharacterId > 0)
                Battle.Scenario.QuestBattle.Disarm(session.CharacterId);
            Clicks.Remove(session);
            Rooms.Remove(session);
            return response;
        }
        if (!Rooms.TryGetValue(session, out var room))
            return response;
        // The processor's 080D has reset the room state already (FirstBattleSessionState.Reset before its 680B).
        if (opcode == GameOpcode.QuestRoomClose && session.CharacterId == room.Character)
            return Closed(session, request, response, world, repository, room);
        // Withdraw (080A selector 1) and Leave (0806) end the Confirm: the armed battle with it.
        if ((opcode == GameOpcode.QuestRoomLeave || opcode == GameOpcode.QuestRoomReady && request.Length == 11 && request[10] == 1) &&
            !session.FirstBattle.LaunchWritten)
            Battle.Scenario.QuestBattle.Disarm(room.Character);
        var state = session.FirstBattle;
        if (state.CharacterId != room.Character || state.Handle != room.Handle || state.Phase == FirstBattlePhase.None ||
            session.CharacterId != room.Character)
        {
            Rooms.Remove(session);
            return response;
        }
        return opcode switch
        {
            GameOpcode.QuestRoomDescriptor => Describe(session, request, response, repository, room),
            GameOpcode.QuestRoomReady => Readied(session, request, response, room),
            _ => response,
        };
    }

    /// <summary>A Confirm the processor took (S2C 080A ready, then the delayed 6C01 / 6D01).</summary>
    private static GameProtocolResult Readied(GameSessionContext session, ReadOnlySpan<byte> request, GameProtocolResult response, Room room)
    {
        if (request.Length != 11 || request[10] != 0 || response.Frames.Count != 2 || response.Frames[0].Packets.Count != 1 ||
            response.Frames[1].Delay <= TimeSpan.Zero || session.FirstBattle.Phase != FirstBattlePhase.LaunchScheduled)
            return response;
        var ready = response.Frames[0].Packets[0];
        if (!IsReply(ready, request, GameOpcode.QuestRoomReady) || Read32(ready, 6) != 0 || ready.Length < 19 || ready[18] != 1)
            return response;
        var admission = new Battle.BattleAdmission(session.AccountId, room.Character, room.Handle, session.ConnectionId, session.FirstBattle.Generation);
        // The room's Battle Preparations choice (080C) goes with the battle: the special item into 02:06, the support item onto the record
        // (Battle/Scenario/QuestBattle.Items.cs).
        var items = QuestRoomPreparation.TryGetChoice(session, out var pick)
            ? new Battle.Scenario.QuestBattle.ItemPick(pick.SpecialItemId, pick.SupportItemId)
            : Battle.Scenario.QuestBattle.ItemPick.None;
        Battle.Scenario.QuestBattle.Arm(admission, room.Battle, items);
        ConsoleLog.Info($"Game[{session.ConnectionId}] QUEST room {room.Handle}: Confirm arms the battle of quest {room.Battle.Task} for the handoff" +
            (items == Battle.Scenario.QuestBattle.ItemPick.None ? "." : $", with special item {items.Special} and support item {items.Support}."));
        return response;
    }

    private static GameProtocolResult Describe(GameSessionContext session, ReadOnlySpan<byte> request, GameProtocolResult response,
        IGameRepository repository, Room room)
    {
        if (request.Length != 10 || !SingleReply(response, out var reply) || !IsReply(reply, request, GameOpcode.QuestRoomDescriptor) ||
            session.CurrentSceneKey != FirstBattleWireCodec.PreparationSceneKey || session.PendingSceneKey != 0 ||
            repository.GetCharacter(session.AccountId, room.Character) is not { } character)
            return response;
        var status = Read32(reply, 6);
        var handle = Read32(request, 6);
        if (status == 0 && reply.Length >= 14 && Read32(reply, 10) == room.Handle)
            return GameProtocolResult.One(BuildDescriptor(room.Battle, Read32(request, 2), room.Handle, character));
        if (status != -1 || !AdmitsFirstDescriptor(handle) || session.FirstBattle.Phase != FirstBattlePhase.PreparationActive ||
            !session.FirstBattle.TryDescribePreparation(room.Character))
            return response;
        ConsoleLog.Info($"Game[{session.ConnectionId}] QUEST room {room.Handle} of quest {room.Battle.Task}: the first 080B (handle {handle}) gets the descriptor.");
        return GameProtocolResult.One(BuildDescriptor(room.Battle, Read32(request, 2), room.Handle, character));
    }

    private static GameProtocolResult Closed(GameSessionContext session, ReadOnlySpan<byte> request, GameProtocolResult response,
        WorldSnapshot world, IGameRepository repository, Room room)
    {
        if (!response.Frames.SelectMany(frame => frame.Packets).Any(packet => packet.Length >= 2 &&
                BinaryPrimitives.ReadUInt16BigEndian(packet) == (ushort)GameOpcode.SceneTransition) ||
            session.PendingSceneKey != room.Scene)
            return response;
        Rooms.Remove(session);
        Battle.Scenario.QuestBattle.Disarm(room.Character);
        if (repository.GetCharacter(session.AccountId, room.Character) is { } character &&
            CourtyardRuler.TryCourtyard(world, character.Force, out var courtyard, out var arrival) && courtyard.Key == room.Scene)
            session.PendingSpawn = arrival;
        ConsoleLog.Info($"Game[{session.ConnectionId}] QUEST room {room.Handle} of quest {room.Battle.Task} closed: back to 0x{room.Scene:X8}, nothing saved.");
        return response;
    }

    public static byte[] BuildDescriptor(QuestBattleTable.Row battle, int sequence, int handle, Character character)
    {
        ArgumentNullException.ThrowIfNull(battle);
        if (handle <= 0)
            throw new ArgumentOutOfRangeException(nameof(handle), "A room's descriptor never carries handle 0.");
        var packet = FirstBattleLobbyCodec.BuildDescriptor(sequence, handle, character);
        var config = packet.AsSpan(ConfigurationInPacket, FirstBattleLobbyCodec.ConfigurationLength);
        BinaryPrimitives.WriteUInt16BigEndian(config[50..], battle.Task);
        config[56] = battle.Map;
        config[181] = 0xFF;
        config[182] = 0;
        return packet;
    }

    /// <summary>Where the descriptor's configuration starts in S2C 080B: opcode, seq, status, handle, u16 length, then the blob.</summary>
    public const int ConfigurationInPacket = 16 + FirstBattleLobbyCodec.ConfigurationOffset;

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

    private static bool SingleReply(GameProtocolResult response, out byte[] packet)
    {
        packet = [];
        if (response.Frames.Count != 1 || response.Frames[0].Packets.Count != 1 || response.Frames[0].Delay != TimeSpan.Zero ||
            response.Frames[0].CanSend is not null)
            return false;
        packet = response.Frames[0].Packets[0];
        return true;
    }

    private static bool IsReply(ReadOnlySpan<byte> reply, ReadOnlySpan<byte> request, GameOpcode opcode) =>
        reply.Length >= 10 && request.Length >= 6 && BinaryPrimitives.ReadUInt16BigEndian(reply) == (ushort)opcode &&
        reply.Slice(2, 4).SequenceEqual(request.Slice(2, 4));

    private static int Read32(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadInt32BigEndian(bytes[offset..]);
}
