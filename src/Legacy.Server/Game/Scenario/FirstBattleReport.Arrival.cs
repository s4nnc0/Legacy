using System.Buffers.Binary;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;
using Legacy.Server.World;

namespace Legacy.Server.Game.Scenario;

public static partial class FirstBattleReport
{
    /// <summary>
    /// The two static scripts of a plaza that construct actors the scripts of the Instructor construct themselves (the general's slot 0 and
    /// the Instructor's slot 3).
    /// </summary>
    public const int GeneralConstructor = 2010000450, InstructorConstructor = 2010000163;

    public static bool IsPlaza(int sceneKey) => Array.IndexOf(Plazas, sceneKey) >= 0;

    /// <summary>
    /// The Instructor's report after the battle for the grade: 5730206 for S (7), else 5730207 (A after the 8:00 as well; S under scenario
    /// 10 as under 9).
    /// </summary>
    public static int InstructorAfter(byte evaluation) => evaluation == GradeS ? InstructorAfterS : InstructorAfterBelowS;

    private sealed partial class SessionState
    {
        public int Scene;
        public bool Synced, Identity, Position, Appearance, Started;
    }

    private static void MarkReminder(GameSessionContext session)
    {
        var state = States.GetValue(session, _ => new SessionState());
        lock (state.Gate)
        {
            state.ReminderSent = true;
            state.ReminderAgain = false;
        }
    }

    /// <summary>The arrival in a plaza or the House after the First Battle.</summary>
    private static GameProtocolResult Arrival(GameSessionContext session, byte[] request, GameProtocolResult response,
        WorldSnapshot world, IGameRepository repository)
    {
        if (request.Length < 2 || session.AccountId <= 0 || session.CharacterId <= 0 || response.Frames.Count == 0)
            return response;
        var opcode = (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(request);
        switch (opcode)
        {
            case GameOpcode.GameSync when request.Length == 10:
                return Synced(session, request, response, world, repository);
            case GameOpcode.EntityInfo or GameOpcode.EntityPosition or GameOpcode.EntityAppearance or GameOpcode.EntityAppearanceVariant11
                when request.Length == 10 && Read32(request, 6) == GameWireCodec.PlayerEntityId:
                return Hydrated(session, request, response, opcode)
                    ? Start(session, response, world, repository, $"the hydration's {(ushort)opcode:X4}")
                    : response;
            case GameOpcode.SceneControlReady when request.Length == 2:
                return Ready(session, response, world, repository);
            default:
                return response;
        }
    }

    private static GameProtocolResult Synced(GameSessionContext session, byte[] request, GameProtocolResult response,
        WorldSnapshot world, IGameRepository repository)
    {
        var key = Read32(request, 6);
        var state = States.GetValue(session, _ => new SessionState());
        lock (state.Gate)
        {
            state.Scene = 0;
            state.Synced = state.Identity = state.Position = state.Appearance = state.Started = false;
        }
        if (session.CurrentSceneKey != key || session.PendingSceneKey != 0 || !Answered(response, request, GameOpcode.GameSync) ||
            !world.TryGetScene(key, out var scene) || !(scene.Kind == SceneKind.House || IsPlaza(key) && scene.Kind == SceneKind.Generic) ||
            ProgressOf(repository, session) is not { Stage: ScenarioStage.Report573 })
            return response;
        lock (state.Gate)
        {
            state.Scene = key;
            state.Synced = true;
        }
        return scene.Kind == SceneKind.Generic ? Vacate(session, response, scene) : response;
    }

    private static GameProtocolResult Vacate(GameSessionContext session, GameProtocolResult response, Scene scene)
    {
        if (scene.StaticNpcScripts.Count == 0 || !scene.StaticNpcScripts.Any(item => item is GeneralConstructor or InstructorConstructor))
            return response;
        var original = GameWireCodec.BuildStaticNpcScripts(scene.StaticNpcScripts);
        var kept = scene.StaticNpcScripts.Where(item => item is not (GeneralConstructor or InstructorConstructor)).ToArray();
        var replacement = kept.Length == 0 ? null : GameWireCodec.BuildStaticNpcScripts(kept);
        GameOutboundFrame[]? frames = null;
        for (var f = 0; f < response.Frames.Count; f++)
        {
            var frame = response.Frames[f];
            if (!frame.Packets.Any(packet => packet.AsSpan().SequenceEqual(original)))
                continue;
            var packets = frame.Packets.Where(packet => replacement is not null || !packet.AsSpan().SequenceEqual(original))
                .Select(packet => replacement is not null && packet.AsSpan().SequenceEqual(original) ? replacement : packet).ToArray();
            frames ??= [.. response.Frames];
            frames[f] = frame with { Packets = packets };
        }
        if (frames is null)
            return response;
        ConsoleLog.Info($"Game[{session.ConnectionId}] after the First Battle (retail): plaza 0x{scene.Key:X8} synced with {kept.Length} static " +
            "script(s); the general's slot 0 and the Instructor's slot 3 stay vacant for the Instructor's own command 34.");
        return response with { Frames = frames };
    }

    /// <summary>Records the reply of the own body's hydration; true when this reply completed Identity, Position and Appearance.</summary>
    private static bool Hydrated(GameSessionContext session, byte[] request, GameProtocolResult response, GameOpcode opcode)
    {
        if (!States.TryGetValue(session, out var state))
            return false;
        foreach (var packet in response.Frames.SelectMany(frame => frame.Packets))
        {
            if (packet.Length < 14 || BinaryPrimitives.ReadUInt16BigEndian(packet) != (ushort)opcode ||
                !packet.AsSpan(2, 4).SequenceEqual(request.AsSpan(2, 4)) || Read32(packet, 6) != 0 ||
                Read32(packet, 10) != GameWireCodec.PlayerEntityId)
                continue;
            lock (state.Gate)
            {
                if (!state.Synced || state.Scene != session.CurrentSceneKey)
                    return false;
                var before = state.Identity && state.Position && state.Appearance;
                if (opcode == GameOpcode.EntityInfo)
                    state.Identity = true;
                else if (opcode == GameOpcode.EntityPosition)
                    state.Position = packet.Length == 22;
                else
                    state.Appearance = packet.Length == 47 && BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(14)) == 31;
                return !before && state.Identity && state.Position && state.Appearance;
            }
        }
        return false;
    }

    private static GameProtocolResult Ready(GameSessionContext session, GameProtocolResult response, WorldSnapshot world,
        IGameRepository repository)
    {
        var ready = GameWireCodec.BuildSceneControlReady();
        return response.Frames.Any(frame => frame.Packets.Any(packet => packet.AsSpan().SequenceEqual(ready)))
            ? Start(session, response, world, repository, "6819")
            : response;
    }

    /// <summary>
    /// The start of the arrival (<paramref name="trigger"/>: the hydration's reply or a 6819), appended last to the answer's last frame.
    /// </summary>
    private static GameProtocolResult Start(GameSessionContext session, GameProtocolResult response, WorldSnapshot world,
        IGameRepository repository, string trigger)
    {
        if (!States.TryGetValue(session, out var state) ||
            session.PendingSceneKey != 0 || session.OutstandingClientScript is not null || session.ClickMenuOpen ||
            session.PendingFarewellRemoval != 0 || session.Lieutenants.FarewellEntityId != 0 ||
            session.FirstBattle.Phase != FirstBattlePhase.None || !world.TryGetScene(session.CurrentSceneKey, out var scene))
            return response;
        int selector;
        bool resent;
        CharacterProgress? offered = null;
        lock (state.Gate)
        {
            if (state.Report is not null)
                return response;
            var again = state.ReminderAgain && scene.Kind == SceneKind.House;
            resent = again;
            if (!again && (!state.Synced || state.Started || state.Scene != scene.Key || !state.Identity || !state.Position || !state.Appearance))
                return response;
            var progress = ProgressOf(repository, session);
            if (progress is not { Stage: ScenarioStage.Report573 })
                return response;
            if (scene.Kind == SceneKind.House)
            {
                if (!progress.FirstBattleReportSettled || (state.ReminderSent && !again))
                    return response;
                selector = HouseReminderSelector;
                state.ReminderSent = true;
                state.ReminderAgain = false;
            }
            else if (IsPlaza(scene.Key) && scene.Kind == SceneKind.Generic)
            {
                selector = InstructorAfter(progress.FirstBattleEvaluation);
                offered = progress;
            }
            else
                return response;
            state.Started = true;
        }
        // The report's command 45 opens the reward panel: its settlement is offered with this 7602 and only with it.
        if (offered is not null && !FirstBattleReward.Offer(session, offered, selector, scene.Key))
            return response;
        Own(session, selector);
        ConsoleLog.Info($"Game[{session.ConnectionId}] after the First Battle (retail): {trigger} in 0x{scene.Key:X8} starts {selector}, entity slot 1 the player.");
        var start = ClientScriptArguments.BuildStartWithEntity(selector, 1, GameWireCodec.PlayerEntityId);
        var last = response.Frames.Count - 1;
        var frames = response.Frames.ToArray();
        frames[last] = frames[last] with { Packets = [.. frames[last].Packets, start] };
        // A 7602 sent again after a 7605 is not its frame's last packet.
        if (resent && OwnIdentity(session, repository, 0) is { } identity)
            frames[last] = frames[last] with { Packets = [.. frames[last].Packets, identity] };
        return response with { Frames = frames };
    }

    private static bool Answered(GameProtocolResult response, byte[] request, GameOpcode opcode) =>
        response.Frames.SelectMany(frame => frame.Packets).Any(packet => packet.Length >= 10 &&
            BinaryPrimitives.ReadUInt16BigEndian(packet) == (ushort)opcode && packet.AsSpan(2, 4).SequenceEqual(request.AsSpan(2, 4)) &&
            Read32(packet, 6) == 0);
}
