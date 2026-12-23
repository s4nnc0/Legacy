using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;
using Legacy.Server.Protocol;
using Legacy.Server.World;

namespace Legacy.Server.Game.Scenario;

/// <summary>Zuo Ci's gates under testing.progression retail.</summary>
public static class PlazaGates
{
    public const int FlasksGate = 270152, BasesGate = 270161, ItemsGate = 270108;

    private sealed class State
    {
        public readonly object Gate = new();
        public int Plaza;
        public int Selector;
        public bool Synced, Identity, Position, Appearance, Started;
        /// <summary>
        /// The Courtyard the character came from, its Instructor (slot 2) and his place there; Marked once its 0B08 is answered.
        /// </summary>
        public int Courtyard, Instructor;
        public ushort X, Z;
        public bool Marked;
    }

    private static readonly ConditionalWeakTable<GameSessionContext, State> States = new();

    /// <summary>The gate of a Stage, or 0 (no gate).</summary>
    public static int SelectorFor(ScenarioStage stage) => stage switch
    {
        ScenarioStage.Flasks574 => FlasksGate,
        ScenarioStage.Base545 => BasesGate,
        ScenarioStage.Items546 => ItemsGate,
        _ => 0,
    };

    /// <summary>The scripts this type starts.</summary>
    public static bool StartedHere(int? selector) => selector is FlasksGate or BasesGate or ItemsGate;

    /// <summary>Whether <paramref name="sceneKey"/> is a plaza (West, Central, East) of a city 0x0003FFzz.</summary>
    public static bool IsPlaza(int sceneKey) => (sceneKey & 0x7FFF0000) == 0x00030000 && (sceneKey & 0xFF) is 0x02 or 0x03 or 0x04 &&
        ((sceneKey >> 8) & 0xFF) is 1 or 2 or 3;

    /// <summary>The answer with the gates' rules; every other answer is the object it is.</summary>
    public static GameProtocolResult Apply(GameSessionContext session, byte[] request, GameProtocolResult response, WorldSnapshot world,
        IGameRepository repository)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(response);
        if (!ProgressionRules.Retail || request.Length < 2 || session.AccountId <= 0 || session.CharacterId <= 0)
            return response;
        var opcode = BinaryPrimitives.ReadUInt16BigEndian(request);
        State? state;
        switch (opcode)
        {
            case (ushort)GameOpcode.SceneInteraction when request.Length == 10:
                Staged(session, response, repository);
                return response;
            case (ushort)GameOpcode.GameSync when request.Length == 10:
                Synced(session, request, response);
                return response;
            case (ushort)GameOpcode.EntityInfo or (ushort)GameOpcode.EntityPosition or (ushort)GameOpcode.EntityAppearance or
                (ushort)GameOpcode.EntityAppearanceVariant11 when request.Length == 10 && Read32(request, 6) == GameWireCodec.PlayerEntityId:
                if (!States.TryGetValue(session, out state))
                    return response;
                Hydrated(session, state, request, response, (GameOpcode)opcode);
                return Start(session, state, response, repository);
            case (ushort)GameOpcode.SceneControlReady when request.Length == 2:
                return States.TryGetValue(session, out state) ? Start(session, state, response, repository) : response;
            case LocationMarkers.EntityRequest when request.Length == LocationMarkers.EntityRequestLength:
                return States.TryGetValue(session, out state) ? Marked(session, state, request, response) : response;
        }
        return response;
    }

    /// <summary>The gate's C2S 0B08 {seq, the Instructor}.</summary>
    private static GameProtocolResult Marked(GameSessionContext session, State state, byte[] request, GameProtocolResult response)
    {
        var sequence = Read32(request, 2);
        if (response.Frames.Count != 1 || response.Frames[0].Packets.Count != 1 || response.Frames[0].Packets[0] is not { Length: >= 6 } answer ||
            BinaryPrimitives.ReadUInt16BigEndian(answer) != LocationMarkers.EntityRequest || Read32(answer, 2) != sequence)
            return response;
        int courtyard;
        ushort x, z;
        lock (state.Gate)
        {
            if (!state.Started || state.Marked || state.Instructor == 0 || Read32(request, 6) != state.Instructor ||
                state.Plaza != session.CurrentSceneKey || session.PendingSceneKey != 0)
                return response;
            state.Marked = true;
            (courtyard, x, z) = (state.Courtyard, state.X, state.Z);
        }
        ConsoleLog.Info($"Game[{session.ConnectionId}] plaza 0x{session.CurrentSceneKey:X8} (retail): Zuo Ci's gate {state.Selector}: 0B08 (seq {sequence}) " +
            $"the Courtyard 0x{courtyard:X8} at {x}, {z}.");
        return GameProtocolResult.One(BuildCourtyardReply(sequence, courtyard, x, z));
    }

    /// <summary>The gate's S2C 0B08 with its one icon: 19 + 6 bytes.</summary>
    public const int CourtyardReplyLength = 25;

    /// <summary>
    /// S2C 0B08 of a gate: <c>0B 08 | u32 sequence | i32 0 | u32 the Courtyard's key | u16 x | u16 z | 01 | u16 214 | u16 x | u16 z</c>.
    /// </summary>
    public static byte[] BuildCourtyardReply(int sequence, int courtyard, ushort x, ushort z)
    {
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(LocationMarkers.EntityRequest);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        writer.WriteInt32(courtyard);
        writer.WriteUInt16(x);
        writer.WriteUInt16(z);
        writer.WriteByte(1);
        writer.WriteUInt16(CityCourtyard.InstructorRole);
        writer.WriteUInt16(x);
        writer.WriteUInt16(z);
        var reply = writer.ToArray();
        if (reply.Length != CourtyardReplyLength)
            throw new InvalidOperationException($"S2C 0B08 of {reply.Length} bytes: the client takes only 10 or 19 + 6n.");
        return reply;
    }

    /// <summary>A door of the Courtyard answered with 680B of a plaza of its city, a quest open: the gate waits for the arrival.</summary>
    private static void Staged(GameSessionContext session, GameProtocolResult response, IGameRepository repository)
    {
        var pending = session.PendingSceneKey;
        if (pending == 0 || !response.Frames.Any(frame => frame.Packets.Any(packet => packet.Length >= 6 &&
                BinaryPrimitives.ReadUInt16BigEndian(packet) == (ushort)GameOpcode.SceneTransition && Read32(packet, 2) == pending)))
            return;
        States.Remove(session);
        var current = session.CurrentSceneKey;
        if (!IsPlaza(pending) || (pending & ~0xFF) != (current & ~0xFF) || !CityCourtyard.TryGetCity(current, out var city) || city.CourtyardKey != current)
            return;
        var stage = ProgressOf(repository, session)?.Stage;
        var selector = stage is { } known ? SelectorFor(known) : 0;
        if (selector == 0)
            return;
        // The Courtyard's Instructor as the client was shown him (his 030A marker's place); none: the gate goes without slot 2.
        var instructor = CityNpcRoster.ForSession(session, current).FirstOrDefault(npc => npc.RoleCode == CityCourtyard.InstructorRole &&
            (npc.EntityId & unchecked((int)0xFF000000)) == 0x01000000 && (npc.EntityId & 0xFFFFFF) != 0 && npc.X >= 0 && npc.Z >= 0);
        States.AddOrUpdate(session, new State
        {
            Plaza = pending, Selector = selector, Courtyard = current, Instructor = instructor?.EntityId ?? 0,
            X = (ushort)(instructor?.X ?? 0), Z = (ushort)(instructor?.Z ?? 0),
        });
        ConsoleLog.Info($"Game[{session.ConnectionId}] Courtyard 0x{current:X8} to the plaza 0x{pending:X8} with Stage {stage} (retail): Zuo Ci's gate {selector} on the arrival" +
            (instructor is null ? ", no Instructor for its slot 2." : $", slot 2 the Instructor 0x{instructor.EntityId:X8}."));
    }

    private static void Synced(GameSessionContext session, byte[] request, GameProtocolResult response)
    {
        if (!States.TryGetValue(session, out var state))
            return;
        var key = Read32(request, 6);
        lock (state.Gate)
        {
            if (state.Plaza != key || state.Started)
            {
                States.Remove(session);
                return;
            }
            state.Synced = session.CurrentSceneKey == key && session.PendingSceneKey == 0 && Replied(response, request, (ushort)GameOpcode.GameSync);
            state.Identity = state.Position = state.Appearance = false;
        }
    }

    private static void Hydrated(GameSessionContext session, State state, byte[] request, GameProtocolResult response, GameOpcode opcode)
    {
        foreach (var packet in response.Frames.SelectMany(frame => frame.Packets))
        {
            if (packet.Length < 14 || BinaryPrimitives.ReadUInt16BigEndian(packet) != (ushort)opcode ||
                !packet.AsSpan(2, 4).SequenceEqual(request.AsSpan(2, 4)) || Read32(packet, 6) != 0 ||
                Read32(packet, 10) != GameWireCodec.PlayerEntityId)
                continue;
            lock (state.Gate)
            {
                if (!state.Synced || state.Plaza != session.CurrentSceneKey)
                    return;
                if (opcode == GameOpcode.EntityInfo)
                    state.Identity = true;
                else if (opcode == GameOpcode.EntityPosition)
                    state.Position = packet.Length == 22;
                else
                    state.Appearance = packet.Length == 47 && BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(14)) == 31;
            }
            return;
        }
    }

    private static GameProtocolResult Start(GameSessionContext session, State state, GameProtocolResult response, IGameRepository repository)
    {
        int selector;
        lock (state.Gate)
        {
            if (!state.Synced || state.Started || state.Plaza != session.CurrentSceneKey || !state.Identity || !state.Position || !state.Appearance)
                return response;
            selector = state.Selector;
        }
        if (response.Frames.Count == 0 || session.PendingSceneKey != 0 || session.OutstandingClientScript is not null || session.ClickMenuOpen ||
            session.PendingFarewellRemoval != 0 || session.Lieutenants.FarewellEntityId != 0 || session.FirstBattle.Phase != FirstBattlePhase.None)
            return response;
        // The quest may have moved on since the door (a reconnect never reaches here: its arrival is the House).
        var stage = ProgressOf(repository, session)?.Stage;
        if (stage is not { } known || SelectorFor(known) != selector)
        {
            States.Remove(session);
            return response;
        }
        lock (state.Gate)
            state.Started = true;
        session.OutstandingClientScript = selector;
        session.StartedClientScripts.Add(selector);
        ConsoleLog.Info($"Game[{session.ConnectionId}] plaza 0x{session.CurrentSceneKey:X8} (retail): Zuo Ci's gate {selector} (Stage {known}), entity slot 1 the player" +
            (state.Instructor != 0 ? $", slot 2 the Instructor 0x{state.Instructor:X8}" : "") + "; nothing is saved.");
        var start = BuildStart(selector, state.Instructor);
        var frames = response.Frames.ToArray();
        var last = frames.Length - 1;
        frames[last] = frames[last] with { Packets = [.. frames[last].Packets, start] };
        return response with { Frames = frames };
    }

    /// <summary>
    /// S2C 7602 of a gate: slot 1 the player (tag 0x11, class 0, the varint of 0x100) and, for an Instructor, slot 2 that class-1 entity.
    /// </summary>
    public static byte[] BuildStart(int selector, int instructor)
    {
        if (instructor == 0)
            return ClientScriptArguments.BuildStartWithEntity(selector, 1, GameWireCodec.PlayerEntityId);
        if (selector <= 0 || (instructor & unchecked((int)0xFF000000)) != 0x01000000 || (instructor & 0xFFFFFF) == 0)
            throw new ArgumentOutOfRangeException(nameof(instructor));
        var block = new List<byte>(ClientScriptArguments.BuildEntity(1, GameWireCodec.PlayerEntityId)) { 0x21, 0x01, 0x00 };
        block.AddRange(ClientScriptArguments.EncodeUnsigned((uint)instructor & 0xFFFFFF));
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16((ushort)GameOpcode.StartClientScript);
        writer.WriteInt32(selector);
        writer.WriteUInt16((ushort)block.Count);
        writer.WriteBytes(block.ToArray());
        return writer.ToArray();
    }

    private static bool Replied(GameProtocolResult response, byte[] request, ushort opcode) =>
        response.Frames.SelectMany(frame => frame.Packets).Any(packet => packet.Length >= 10 && BinaryPrimitives.ReadUInt16BigEndian(packet) == opcode &&
            packet.AsSpan(2, 4).SequenceEqual(request.AsSpan(2, 4)) && Read32(packet, 6) == 0);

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

    private static int Read32(byte[] packet, int at) => BinaryPrimitives.ReadInt32BigEndian(packet.AsSpan(at));
}
