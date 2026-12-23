using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Diagnostics;
using Legacy.Server.Persistence;
using Legacy.Server.World;

namespace Legacy.Server.Game;

/// <summary>Post-handler onboarding adapter.</summary>
public static class HouseIntroductionProtocol
{
    private sealed class Introduction(
        IGameRepository repository, WorldSnapshot world, int account, int character,
        DateTimeOffset createdAt, byte force, HouseRulerCatalog ruler)
    {
        public readonly IGameRepository Repository = repository;
        public readonly WorldSnapshot World = world;
        public readonly int Account = account;
        public readonly int Character = character;
        public readonly DateTimeOffset CreatedAt = createdAt;
        public readonly byte Force = force;
        public readonly HouseRulerCatalog Ruler = ruler;
        public int Scene;
        public bool Synced;
        public bool Identity;
        public bool Position;
        public bool Appearance;
        public bool Attempted;
        public bool Running;
    }

    private static readonly ConditionalWeakTable<GameSessionContext, Introduction> Introductions = new();

    public static GameProtocolResult Apply(GameSessionContext session, ReadOnlySpan<byte> request,
        GameProtocolResult response, WorldSnapshot world, IGameRepository repository)
    {
        if (request.Length < 2) return response;
        var opcode = (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(request);
        // testing.progression retail: the House entry's command 195, its answer and the 6819 of its destroy
        // (Game.Scenario.HouseIntroAfterTask195).
        if (Legacy.Server.Configuration.ProgressionRules.Retail) Legacy.Server.Game.Scenario.HouseIntroAfterTask195.Observe(session, request);
        if (opcode == GameOpcode.Login)
        {
            Introductions.Remove(session);
            return response;
        }
        // testing.houseVisit retail: a friend's House is no House of the visitor's own, so its introduction neither arms nor runs there
        // (HouseVisit).
        if (HouseVisit.On && HouseVisit.Visiting(session)) return response;
        if (opcode is not (GameOpcode.GameSync or GameOpcode.EntityInfo or GameOpcode.EntityPosition or
            GameOpcode.EntityAppearance or GameOpcode.EntityAppearanceVariant11 or GameOpcode.ClientScriptCompletion or
            GameOpcode.RoomState or GameOpcode.SceneLoad or GameOpcode.SceneInteraction or GameOpcode.SceneControlReady))
            return response;
        if (repository is not IHouseIntroductionRepository progress || session.AccountId <= 0 || session.CharacterId <= 0)
            return response;

        Introductions.TryGetValue(session, out var intro);
        var character = repository.GetCharacter(session.AccountId, session.CharacterId);
        if (intro is not null && (!ReferenceEquals(intro.Repository, repository) || !ReferenceEquals(intro.World, world) ||
            intro.Account != session.AccountId || intro.Character != session.CharacterId ||
            character is null || intro.CreatedAt != character.CreatedAt || intro.Force != character.Force))
        {
            Invalidate(session, intro);
            Introductions.Remove(session);
            intro = null;
        }
        if (character is null || !world.TryGetScene(session.CurrentSceneKey, out var scene) ||
            scene.Kind != SceneKind.House || !LieutenantHouse.IsHouse(scene.Key) || session.PendingSceneKey != 0 ||
            session.FirstBattle.Phase != FirstBattlePhase.None || session.FirstBattleResults.Phase != FirstBattleResultsPhase.None)
        {
            if (intro is not null) Invalidate(session, intro);
            return response;
        }

        if (opcode == GameOpcode.GameSync)
        {
            if (request.Length != 10 || BinaryPrimitives.ReadInt32BigEndian(request[6..]) != scene.Key ||
                response.Frames.Count == 0 || response.Frames[0].Packets.Count == 0 ||
                !IsReply(response.Frames[0].Packets[0], request, opcode, 0) ||
                progress.IsHouseIntroductionCompleted(session.AccountId, session.CharacterId) ||
                !HouseIntroductionRulers.TryGet(character.Force, out var ruler))
                return response;
            if (intro is null)
            {
                intro = new(repository, world, session.AccountId, session.CharacterId, character.CreatedAt, character.Force, ruler);
                Introductions.Add(session, intro);
            }
            if (!intro.Synced)
            {
                intro.Scene = scene.Key;
                intro.Synced = true;
                intro.Identity = intro.Position = intro.Appearance = false;
            }
            return response;
        }
        if (intro is null || !intro.Synced || intro.Scene != scene.Key) return response;

        if (opcode == GameOpcode.ClientScriptCompletion)
        {
            if (!intro.Running || request.Length != 14 ||
                BinaryPrimitives.ReadInt32BigEndian(request[10..]) != HouseIntroductionWireCodec.Selector)
                return response;
            if (!SingleReply(response, out var acknowledgement) || acknowledgement.Length != 10 ||
                !IsReply(acknowledgement, request, opcode, 1))
                return response;
            intro.Running = false;
            var completed = false;
            if (BinaryPrimitives.ReadInt32BigEndian(request[6..]) == 0 &&
                session.PendingFarewellRemoval == 0 && session.Lieutenants.FarewellEntityId == 0)
            {
                try { completed = progress.TryCompleteHouseIntroduction(intro.Account, intro.Character, intro.CreatedAt); }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    ConsoleLog.Warning($"Game[{session.ConnectionId}] House intro save failed ({exception.GetType().Name}); completion remains retryable after reconnect.");
                }
            }
            ConsoleLog.Info($"Game[{session.ConnectionId}] House intro ended for character {intro.Character}; persisted={completed}.");
            // There is no attempt nonce in 7602.
            return response;
        }
        if (opcode is GameOpcode.SceneLoad or GameOpcode.RoomState)
        {
            Invalidate(session, intro);
            return response;
        }
        if ((intro.Attempted && !intro.Running) || progress.IsHouseIntroductionCompleted(intro.Account, intro.Character)) return response;
        if (!SingleReply(response, out var reply)) return response;
        byte[]? hydrated = null;
        if (opcode is GameOpcode.EntityInfo or GameOpcode.EntityPosition or
            GameOpcode.EntityAppearance or GameOpcode.EntityAppearanceVariant11)
        {
            if (request.Length != 10 || BinaryPrimitives.ReadInt32BigEndian(request[6..]) != GameWireCodec.PlayerEntityId ||
                reply.Length < 14 || !IsReply(reply, request, opcode, 0) ||
                BinaryPrimitives.ReadInt32BigEndian(reply.AsSpan(10)) != GameWireCodec.PlayerEntityId)
                return response;
            if (opcode == GameOpcode.EntityInfo)
            {
                try { hydrated = HouseIntroductionWireCodec.WithPlayerContext(reply, intro.Ruler, character.Name, character.ServerId); }
                catch (ArgumentException)
                {
                    intro.Identity = false;
                    ConsoleLog.Warning($"Game[{session.ConnectionId}] House intro deferred: local-player identity does not match its native format.");
                    return response;
                }
                intro.Identity = true;
            }
            else if (opcode == GameOpcode.EntityPosition) intro.Position = reply.Length == 22;
            else intro.Appearance = reply.Length == 47 && BinaryPrimitives.ReadUInt16BigEndian(reply.AsSpan(14)) == 31;
        }
        else if (opcode != GameOpcode.SceneControlReady || request.Length != 2 ||
            !reply.AsSpan().SequenceEqual(GameWireCodec.BuildSceneControlReady())) return response;

        var output = hydrated is null ? response : ReplaceReply(response, hydrated);
        if (intro.Attempted || !intro.Identity || !intro.Position || !intro.Appearance || session.OutstandingClientScript is not null ||
            session.ClickMenuOpen || session.PendingFarewellRemoval != 0 || session.Lieutenants.FarewellEntityId != 0)
            return output;
        if (Legacy.Server.Configuration.ProgressionRules.Retail && !Legacy.Server.Game.Scenario.HouseIntroAfterTask195.MayStart(session)) return output;
        intro.Attempted = intro.Running = true;
        session.OutstandingClientScript = HouseIntroductionWireCodec.Selector;
        session.StartedClientScripts.Add(HouseIntroductionWireCodec.Selector);
        ConsoleLog.Info($"Game[{session.ConnectionId}] starting House intro5730184 for character {intro.Character}; Force={intro.Force}, Ruler={intro.Ruler}, player hydration complete.");
        return new([output.Frames[0] with { Packets = [output.Frames[0].Packets[0], HouseIntroductionWireCodec.BuildStart()] }]);
    }

    private static void Invalidate(GameSessionContext session, Introduction intro)
    {
        intro.Synced = intro.Running = intro.Identity = intro.Position = intro.Appearance = false;
        if (session.OutstandingClientScript == HouseIntroductionWireCodec.Selector)
            session.OutstandingClientScript = null;
    }
    private static bool IsReply(byte[] reply, ReadOnlySpan<byte> request, GameOpcode opcode, int result)
        => request.Length >= 6 && reply.Length >= 10 && BinaryPrimitives.ReadUInt16BigEndian(reply) == (ushort)opcode &&
            reply.AsSpan(2, 4).SequenceEqual(request.Slice(2, 4)) && BinaryPrimitives.ReadInt32BigEndian(reply.AsSpan(6)) == result;
    private static bool SingleReply(GameProtocolResult response, out byte[] reply)
    {
        reply = [];
        if (response.Frames.Count != 1 || response.Frames[0].Packets.Count != 1 ||
            response.Frames[0].Delay != TimeSpan.Zero || response.Frames[0].CanSend is not null ||
            response.Frames[0].Cancellation.CanBeCanceled) return false;
        reply = response.Frames[0].Packets[0];
        return true;
    }
    private static GameProtocolResult ReplaceReply(GameProtocolResult response, byte[] packet)
        => new([response.Frames[0] with { Packets = [packet] }]);
}
