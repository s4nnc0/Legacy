using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Login;
using Legacy.Server.Persistence;
using Legacy.Server.World;

namespace Legacy.Server.Game.Scenario;

public static class CityQuestRoom
{
    /// <summary>C2S 0803's length: opcode, seq, workflow, mode, target, u16 length, the 207 bytes.</summary>
    public const int AcceptLength = 2 + 4 + 2 + 1 + 4 + 2 + FirstBattleWireCodec.LegacyConfigurationLength;

    /// <summary>C2S 0805's lengths: opcode, seq, workflow, mode, target, handle, the final byte, the optional marker.</summary>
    public const int FinalizeLength = 2 + 4 + 2 + 1 + 4 + 4 + 1;

    private sealed record Listing(int Character, int Scene, int Clerk, IReadOnlyList<ushort> Quests);

    private sealed record Accepted(int Character, int Scene, int Clerk, int Handle, CityQuestBattles.Battle Battle);

    private sealed class State
    {
        public readonly object Gate = new();
        public Listing? Listing;
        public Accepted? Accepted;
    }

    private static readonly ConditionalWeakTable<GameSessionContext, State> States = new();

    public static void Listed(GameSessionContext session, int clerk, IEnumerable<ushort> quests)
    {
        ArgumentNullException.ThrowIfNull(session);
        var state = States.GetValue(session, _ => new State());
        lock (state.Gate)
        {
            state.Listing = new Listing(session.CharacterId, session.CurrentSceneKey, clerk, [.. quests]);
            state.Accepted = null;
        }
    }

    /// <summary>C2S 0803 / 0805 to the Clerk of this connection's listing: true with the answer (none for a request refused).</summary>
    public static bool TryProcess(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world, IGameRepository repository,
        out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (packet.Length < 2 || session.AccountId <= 0 || session.CharacterId <= 0 || !States.TryGetValue(session, out var state))
            return false;
        var opcode = (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(packet);
        if (opcode is not (GameOpcode.TutorialBattleAccept or GameOpcode.TutorialBattleFinalize))
            return false;
        Listing? listing;
        Accepted? accepted;
        lock (state.Gate)
        {
            listing = state.Listing;
            accepted = state.Accepted;
        }
        if (listing is null || listing.Character != session.CharacterId || listing.Scene != session.CurrentSceneKey)
            return false;
        // A request to another target is not this Clerk's (the First Battle's Instructor keeps its own way).
        if (packet.Length >= 13 && BinaryPrimitives.ReadInt32BigEndian(packet[9..]) != listing.Clerk)
            return false;
        result = opcode == GameOpcode.TutorialBattleAccept
            ? Accept(session, state, listing, packet, world, repository)
            : Finalize(session, state, accepted, packet, world);
        return true;
    }

    private static GameProtocolResult Accept(GameSessionContext session, State state, Listing listing, ReadOnlySpan<byte> packet,
        WorldSnapshot world, IGameRepository repository)
    {
        if (packet.Length != AcceptLength)
            return Refuse(session, $"0803 of {packet.Length} bytes (not {AcceptLength})");
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        var workflow = BinaryPrimitives.ReadUInt16BigEndian(packet[6..]);
        var mode = packet[8];
        var length = BinaryPrimitives.ReadUInt16BigEndian(packet[13..]);
        var configuration = packet[15..];
        if (workflow != FirstBattleWireCodec.WorkflowTaskId || mode != FirstBattleWireCodec.InteractionMode ||
            length != FirstBattleWireCodec.LegacyConfigurationLength)
            return Refuse(session, $"0803 (seq {sequence}) workflow {workflow}, mode {mode}, length {length}");
        var quest = BinaryPrimitives.ReadUInt16BigEndian(configuration[FirstBattleWireCodec.LegacySelectedTaskOffset..]);
        if (quest == 0 || !listing.Quests.Contains(quest) || !CityQuestBattles.TryGet(quest, out var battle) || !QuestRooms.IsOpen(quest))
            return Refuse(session, $"0803 (seq {sequence}): quest {quest} is not a city quest of the Clerk's list");
        if (session.PendingSceneKey != 0 || session.FirstBattle.Phase != FirstBattlePhase.None || session.OutstandingClientScript is not null ||
            session.LoginToken.Length != LoginTicketRegistry.TokenLength ||
            !world.TryGetScene(FirstBattleWireCodec.PreparationSceneKey, out var preparation) || preparation.Kind != SceneKind.QuestRoom)
            return Refuse(session, $"0803 (seq {sequence}): quest {quest} cannot stage a room now (a room, a script or a scene is held)");
        if (ProgressOf(repository, session) is not { } progress ||
            !progress.ActiveQuests.Any(active => active.QuestId == quest && active.State == QuestState.Accepted))
            return Refuse(session, $"0803 (seq {sequence}): quest {quest} is not Accepted");
        var room = session.FirstBattle;
        room.Issue(session.CharacterId, listing.Scene, listing.Clerk);
        if (!room.TryOffer(session.CharacterId, listing.Scene, listing.Clerk) ||
            !room.TryAccept(session.CharacterId, listing.Scene, listing.Clerk, out var handle) || handle <= 0)
        {
            room.Reset();
            return Refuse(session, $"0803 (seq {sequence}): the room state refused quest {quest}");
        }
        lock (state.Gate)
            state.Accepted = new Accepted(session.CharacterId, listing.Scene, listing.Clerk, handle, battle);
        ConsoleLog.Info($"Game[{session.ConnectionId}] Clerk (retail): 0803 (seq {sequence}) quest {quest}: {{0, handle {handle}}}; " +
            $"the configuration's other bytes {Convert.ToHexString(configuration[..Math.Min(24, configuration.Length)])}…");
        return GameProtocolResult.One(FirstBattleWireCodec.BuildAccept(sequence, handle));
    }

    private static GameProtocolResult Finalize(GameSessionContext session, State state, Accepted? accepted, ReadOnlySpan<byte> packet,
        WorldSnapshot world)
    {
        if (packet.Length is not (FinalizeLength or FinalizeLength + 1))
            return Refuse(session, $"0805 of {packet.Length} bytes");
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        var workflow = BinaryPrimitives.ReadUInt16BigEndian(packet[6..]);
        var mode = packet[8];
        var handle = BinaryPrimitives.ReadInt32BigEndian(packet[13..]);
        var final = packet[17];
        if (workflow != FirstBattleWireCodec.WorkflowTaskId || mode != FirstBattleWireCodec.InteractionMode || final != 0 ||
            packet.Length == FinalizeLength + 1 && packet[18] != FirstBattleWireCodec.OptionalFinalizeMarker ||
            accepted is null || accepted.Handle != handle || accepted.Character != session.CharacterId || accepted.Scene != session.CurrentSceneKey)
            return Refuse(session, $"0805 (seq {sequence}) handle {handle}: no accepted city quest of this handle");
        var room = session.FirstBattle;
        if (session.PendingSceneKey != 0 || session.OutstandingClientScript is not null ||
            !world.TryGetScene(FirstBattleWireCodec.PreparationSceneKey, out var preparation) || preparation.Kind != SceneKind.QuestRoom ||
            !room.TryFinalize(accepted.Character, accepted.Scene, accepted.Clerk, handle) || !room.TryCompleteDialogue(accepted.Character, accepted.Scene))
        {
            room.Reset();
            lock (state.Gate)
                state.Accepted = null;
            return Refuse(session, $"0805 (seq {sequence}) handle {handle}: the room state refused the staging");
        }
        lock (state.Gate)
        {
            state.Accepted = null;
            state.Listing = null;
        }
        QuestRoomSession.Adopt(session, new QuestRoomSession.Room(accepted.Character, accepted.Scene, accepted.Clerk, handle, accepted.Battle.Row));
        CityNpcMenus.Forget(session);
        session.Lieutenants.ClearFarewell();
        session.ClickMenuOpen = false;
        session.PendingSceneKey = preparation.Key;
        session.PendingSpawn = preparation.Spawn;
        ConsoleLog.Info($"Game[{session.ConnectionId}] Clerk (retail): 0805 (seq {sequence}) handle {handle}: {{1}} and 680B 0x{preparation.Key:X8} in one frame; " +
            $"QUEST room {handle} of quest {accepted.Battle.Quest} (map {accepted.Battle.Row.Map}, {accepted.Battle.Row.TimeLimitSeconds / 60}:{accepted.Battle.Row.TimeLimitSeconds % 60:00}).");
        return GameProtocolResult.Aggregate(FirstBattleWireCodec.BuildFinalize(sequence), GameWireCodec.BuildSceneTransition(preparation));
    }

    private static GameProtocolResult Refuse(GameSessionContext session, string what)
    {
        ConsoleLog.Warning($"Game[{session.ConnectionId}] Clerk (retail): {what}; no packet.");
        return GameProtocolResult.None;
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
