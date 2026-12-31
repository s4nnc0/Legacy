using System.Buffers.Binary;
using System.Text;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;
using Legacy.Server.Protocol;
using Legacy.Server.World;

namespace Legacy.Server.Game;

/// <summary>The players of one town scene seeing each other.</summary>
public static partial class ScenePresence
{
    /// <summary>First class-0 id handed to a peer; the client's own body is <see cref="GameWireCodec.PlayerEntityId"/>.</summary>
    public const int FirstEntityId = 0x00000200;
    public const int LastEntityId = 0x0000FFFF;

    /// <summary>Peers shown in one scene.</summary>
    public const int MaximumPeersPerScene = 64;

    /// <summary>Menu of the selected body: 0A05 asks for it, 0A06 reports the picked command.</summary>
    public const ushort SelectionMenuRequest = 0x0A05, SelectionMenuChoice = 0x0A06;

    private sealed class Entry
    {
        public required GameSessionContext Session { get; init; }
        public required Func<IReadOnlyList<byte[]>, Task> Send { get; init; }
        public required int EntityId { get; init; }
        public int SceneKey;
        public int CharacterId;
        public int AccountId;
        public SceneSpawn Pose = new(0, 0, CityNpcRoster.GroundSnapHeight, 0);
        public PeerCompanions.Body? Companion;
        public bool Mounted;
        public bool ShoutStarted;
        public long ShoutStamp;
        public long ShoutUnits;
    }

    private sealed class Lease(long connectionId) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                Detach(connectionId);
        }
    }

    private static readonly object Gate = new();
    private static readonly Dictionary<long, Entry> Entries = [];
    private static int _nextEntityId = FirstEntityId;

    /// <summary>True while the server shows other players; off leaves every connection alone.</summary>
    public static bool Enabled { get; set; } = true;

    /// <summary>Registers a connection and the way to push packets to it; dispose on disconnect.</summary>
    public static IDisposable Attach(GameSessionContext session, Func<IReadOnlyList<byte[]>, Task> send)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(send);
        lock (Gate)
        {
            if (Entries.ContainsKey(session.ConnectionId))
                throw new InvalidOperationException("The Game connection is already present.");
            Entries[session.ConnectionId] = new Entry
            {
                Session = session,
                Send = send,
                EntityId = NextEntityId(),
            };
        }
        return new Lease(session.ConnectionId);
    }

    private static int NextEntityId()
    {
        var used = Entries.Values.Select(entry => entry.EntityId).ToHashSet();
        for (var attempt = 0; attempt <= LastEntityId - FirstEntityId; attempt++)
        {
            if (_nextEntityId is < FirstEntityId or > LastEntityId)
                _nextEntityId = FirstEntityId;
            var candidate = _nextEntityId++;
            if (!used.Contains(candidate))
                return candidate;
        }
        throw new InvalidOperationException("No free peer entity id.");
    }

    private static void Detach(long connectionId)
    {
        Entry? leaving;
        List<Entry> watchers;
        lock (Gate)
        {
            if (!Entries.Remove(connectionId, out leaving))
                return;
            watchers = Visible(leaving.SceneKey, connectionId, leaving);
        }
        if (leaving.SceneKey == 0) return;
        if (leaving.Companion is { } companion) Push(watchers, [PeerCompanions.Removal(leaving.EntityId, companion)], PeerCompanions.Note(leaving.EntityId, "left", leaving.SceneKey, companion)); else
        Push(watchers, [GameWireCodec.BuildEntityRemoval(leaving.EntityId)],
            $"peer {leaving.EntityId:X} left 0x{leaving.SceneKey:X8}");
    }

    /// <summary>True while the Game connection is open.</summary>
    public static bool IsAttached(long connectionId)
    {
        lock (Gate) return Entries.ContainsKey(connectionId);
    }

    /// <summary>The Generic scene a Game connection's body is shown in, 0 for none or a closed connection.</summary>
    public static int SceneKeyOf(long connectionId)
    {
        lock (Gate) return Entries.TryGetValue(connectionId, out var entry) ? entry.SceneKey : 0;
    }

    /// <summary>The Generic scene of a Game connection and of each of other connections, read under one hold of the lock.</summary>
    internal static int SceneKeysOf(long connectionId, ReadOnlySpan<long> others, Span<int> sceneKeys)
    {
        lock (Gate)
        {
            for (var index = 0; index < others.Length; index++)
                sceneKeys[index] = Entries.TryGetValue(others[index], out var other) ? other.SceneKey : 0;
            return Entries.TryGetValue(connectionId, out var entry) ? entry.SceneKey : 0;
        }
    }

    /// <summary>Pushes packets to one open Game connection, outside any lock of the caller.</summary>
    public static bool TryPush(long connectionId, IReadOnlyList<byte[]> packets, string? note)
    {
        ArgumentNullException.ThrowIfNull(packets);
        Entry? target;
        lock (Gate)
        {
            if (!Entries.TryGetValue(connectionId, out target))
                return false;
        }
        Push([target], packets, note);
        return true;
    }

    /// <summary>A Game connection's body as one hold of the lock read it, for <see cref="TownChat"/>.</summary>
    internal readonly record struct ChatPeer(long ConnectionId, int EntityId, int SceneKey, int AccountId, int CharacterId);

    internal static int Relay(long connectionId, Func<ChatPeer, IReadOnlyList<byte[]>> build, string what)
    {
        ArgumentNullException.ThrowIfNull(build);
        ChatPeer speaker;
        List<Entry> listeners;
        lock (Gate)
        {
            if (!Entries.TryGetValue(connectionId, out var entry) || entry.SceneKey == 0)
                return 0;
            speaker = new ChatPeer(connectionId, entry.EntityId, entry.SceneKey, entry.AccountId, entry.CharacterId);
            listeners = Visible(entry.SceneKey, connectionId);
        }
        if (listeners.Count == 0) return 0;
        var packets = build(speaker);
        if (packets.Count == 0) return 0;
        Push(listeners, packets, $"{what} to {listeners.Count} peer(s)");
        return listeners.Count;
    }

    internal static int RelayAmong(long connectionId, Func<ChatPeer, ChatPeer, bool> hears, Func<ChatPeer, IReadOnlyList<byte[]>> build, string what)
    {
        ArgumentNullException.ThrowIfNull(hears);
        ArgumentNullException.ThrowIfNull(build);
        ChatPeer speaker;
        List<(Entry Entry, ChatPeer Peer)> seen;
        lock (Gate)
        {
            if (!Entries.TryGetValue(connectionId, out var entry) || entry.SceneKey == 0)
                return 0;
            speaker = new ChatPeer(connectionId, entry.EntityId, entry.SceneKey, entry.AccountId, entry.CharacterId);
            seen = [.. Visible(entry.SceneKey, connectionId).Select(other =>
                (other, new ChatPeer(other.Session.ConnectionId, other.EntityId, other.SceneKey, other.AccountId, other.CharacterId)))];
        }
        var listeners = seen.Where(item => hears(speaker, item.Peer)).Select(item => item.Entry).ToList();
        if (listeners.Count == 0) return 0;
        var packets = build(speaker);
        if (packets.Count == 0) return 0;
        Push(listeners, packets, $"{what} to {listeners.Count} peer(s)");
        return listeners.Count;
    }

    /// <summary>
    /// The scene of each asked character's newest open Game connection (its CurrentSceneKey, else its PendingSceneKey), read under one hold
    /// of the lock (<see cref="FriendPresence"/>).
    /// </summary>
    internal static Dictionary<int, int> ScenesOfCharacters(IReadOnlySet<int> characterIds)
    {
        ArgumentNullException.ThrowIfNull(characterIds);
        var found = new Dictionary<int, (long Connection, int Scene)>(characterIds.Count);
        lock (Gate)
        {
            foreach (var entry in Entries.Values)
            {
                if (entry.CharacterId <= 0 || !characterIds.Contains(entry.CharacterId))
                    continue;
                var connection = entry.Session.ConnectionId;
                if (found.TryGetValue(entry.CharacterId, out var seen) && seen.Connection > connection)
                    continue;
                var current = entry.Session.CurrentSceneKey;
                found[entry.CharacterId] = (connection, current != 0 ? current : entry.Session.PendingSceneKey);
            }
        }
        var scenes = new Dictionary<int, int>(found.Count);
        foreach (var (character, item) in found)
            scenes[character] = item.Scene;
        return scenes;
    }

    /// <summary>
    /// <see cref="TownChat"/>'s tell: every open Game connection with a character, as one hold of the lock read them, and the asking
    /// connection's own body (null when it has no entry).
    /// </summary>
    internal static List<ChatPeer> ChatRoster(long connectionId, out ChatPeer? own)
    {
        lock (Gate)
        {
            own = Entries.TryGetValue(connectionId, out var mine)
                ? new ChatPeer(connectionId, mine.EntityId, mine.SceneKey, mine.AccountId, mine.CharacterId)
                : null;
            var roster = new List<ChatPeer>(Entries.Count);
            foreach (var entry in Entries.Values)
                if (entry.CharacterId > 0)
                    roster.Add(new ChatPeer(entry.Session.ConnectionId, entry.EntityId, entry.SceneKey, entry.AccountId, entry.CharacterId));
            return roster;
        }
    }

    internal static ChatPeer? PeerInScene(GameSessionContext session, int entityId, out GameSessionContext? peerSession, out ChatPeer? own)
    {
        ArgumentNullException.ThrowIfNull(session);
        peerSession = null;
        own = null;
        lock (Gate)
        {
            if (Entries.TryGetValue(session.ConnectionId, out var mine))
                own = new ChatPeer(session.ConnectionId, mine.EntityId, mine.SceneKey, mine.AccountId, mine.CharacterId);
            if (entityId is < FirstEntityId or > LastEntityId)
                return null;
            var peer = Entries.Values.FirstOrDefault(entry => entry.EntityId == entityId &&
                entry.SceneKey == session.CurrentSceneKey && entry.SceneKey != 0 &&
                entry.Session.ConnectionId != session.ConnectionId && entry.CharacterId > 0);
            if (peer is null)
                return null;
            peerSession = peer.Session;
            return new ChatPeer(peer.Session.ConnectionId, peer.EntityId, peer.SceneKey, peer.AccountId, peer.CharacterId);
        }
    }

    /// <summary>The peer ids a session sees in a scene, for the announced list of its 030A answer.</summary>
    public static IReadOnlyList<int> VisibleEntityIds(GameSessionContext session, int sceneKey)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (!Enabled || sceneKey == 0) return [];
        lock (Gate)
        {
            return Visible(sceneKey, session.ConnectionId).Select(entry => entry.EntityId).ToArray();
        }
    }

    /// <summary>The bodies one connection and its scene show each other, under <see cref="Gate"/>.</summary>
    private static List<Entry> Visible(int sceneKey, long exceptConnectionId, Entry? of = null)
    {
        if (sceneKey == 0)
            return [];
        of ??= Entries.GetValueOrDefault(exceptConnectionId);
        return Entries.Values.Where(entry => entry.SceneKey == sceneKey &&
                entry.Session.ConnectionId != exceptConnectionId && entry.CharacterId > 0 && !HidesTwin(of, entry))
            .Take(MaximumPeersPerScene).ToList();
    }

    /// <summary><see cref="DuplicateLogins.HidesTwin"/> for two entries.</summary>
    private static bool HidesTwin(Entry? of, Entry other) =>
        of is not null && DuplicateLogins.HidesTwin(of.AccountId, of.CharacterId, other.AccountId, other.CharacterId);

    /// <summary>The menu of a selected body, which only another player can open here.</summary>
    public static bool TrySelectionMenu(GameSessionContext session, ReadOnlySpan<byte> packet, out GameProtocolResult result)
    {
        ArgumentNullException.ThrowIfNull(session);
        result = GameProtocolResult.None;
        if (!Enabled || packet.Length < 10 || session.AccountId <= 0 || session.CharacterId <= 0)
            return false;
        var opcode = BinaryPrimitives.ReadUInt16BigEndian(packet);
        if (opcode == SelectionMenuRequest && packet.Length == 10)
        {
            ConsoleLog.Info($"Game[{session.ConnectionId}] selection menu requested for " +
                $"0x{BinaryPrimitives.ReadInt32BigEndian(packet[6..]):X8}; it has no rows.");
            return true;
        }
        if (opcode == SelectionMenuChoice && packet.Length == 11)
        {
            ConsoleLog.Info($"Game[{session.ConnectionId}] selection menu command {packet[10]} picked for " +
                $"0x{BinaryPrimitives.ReadInt32BigEndian(packet[6..]):X8}; nothing is bound to it.");
            return true;
        }
        return false;
    }

    /// <summary>Answers the three record requests the client sends for a peer's body.</summary>
    public static bool TryProcess(GameSessionContext session, ReadOnlySpan<byte> packet, IGameRepository repository,
        out GameProtocolResult result)
    {
        ArgumentNullException.ThrowIfNull(session);
        result = GameProtocolResult.None;
        if (!Enabled || packet.Length != 10 || session.AccountId <= 0 || session.CharacterId <= 0)
            return false;
        var opcode = (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(packet);
        if (opcode is not (GameOpcode.EntityInfo or GameOpcode.EntityPosition or GameOpcode.EntityAppearance or
            GameOpcode.EntityAppearanceVariant11))
            return false;
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        var entityId = BinaryPrimitives.ReadInt32BigEndian(packet[6..]);
        if (PeerMounts.Relayed && opcode == GameOpcode.EntityPosition && MountRecord(session, sequence, entityId, out result)) return true; else
        if (PeerCompanions.Shown && PeerCompanions.IsCompanion(entityId)) return CompanionRecord(session, opcode, sequence, entityId, out result); else
        if (entityId is < FirstEntityId or > LastEntityId)
            return false;
        Entry? peer;
        lock (Gate)
        {
            peer = Entries.Values.FirstOrDefault(entry => entry.EntityId == entityId &&
                entry.SceneKey == session.CurrentSceneKey && entry.SceneKey != 0 &&
                entry.Session.ConnectionId != session.ConnectionId);
        }
        // testing.progression retail: the peer's own Officer, Status and title for its 03:0F, read from the storage itself.
        var shownPeer = Legacy.Server.Configuration.ProgressionRules.Retail && opcode == GameOpcode.EntityInfo && peer is not null ? Legacy.Server.Game.Scenario.RetailProgressPackets.Peer(repository, peer.AccountId, peer.CharacterId) : null;
        repository = PeerRecords.Reader(repository);
        var character = peer is null ? null : repository.GetCharacter(peer.AccountId, peer.CharacterId);
        if (peer is null || character is null)
        {
            result = GameProtocolResult.One(opcode switch
            {
                GameOpcode.EntityInfo => GameWireCodec.BuildEntityInfoFailure(sequence, entityId),
                GameOpcode.EntityPosition => GameWireCodec.BuildEntityPosition(sequence, entityId,
                    new SceneSpawn(0, 0, CityNpcRoster.GroundSnapHeight, 0), -1),
                _ => GameWireCodec.BuildEntityAppearanceFailure(opcode, sequence, entityId),
            });
            return true;
        }
        result = GameProtocolResult.One(opcode switch
        {
            GameOpcode.EntityInfo => WithForce(GameWireCodec.BuildEntityInfo(sequence, entityId, character), character.Force),
            GameOpcode.EntityPosition => GameWireCodec.BuildEntityPosition(sequence, entityId, peer.Pose,
                applyCompanionOffset: false),
            _ => GameWireCodec.BuildEntityAppearance(opcode, sequence, entityId, character),
        });
        if (shownPeer is not null) result = Legacy.Server.Game.Scenario.RetailProgressPackets.WithIdentity(result, shownPeer);
        return true;
    }

    private static byte[] WithForce(byte[] identity, byte force)
    {
        var camp = CityForceRecords.CampOf(force);
        if (camp != 0 && identity.Length > CityForceRecords.IdentityForceOffset)
            identity[CityForceRecords.IdentityForceOffset] = camp;
        return identity;
    }

    /// <summary>Post-processing of an accepted packet: scene entry, walking, chat and departure reach the peers.</summary>
    public static GameProtocolResult Apply(GameSessionContext session, ReadOnlySpan<byte> request,
        GameProtocolResult response, WorldSnapshot world, IGameRepository repository)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (!Enabled || request.Length < 2 || session.AccountId <= 0 || session.CharacterId <= 0)
            return response;
        var opcode = (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(request);
        switch (opcode)
        {
            case GameOpcode.GameSync when request.Length == 10 && PeerCompanions.Shown:
                return OnSceneWithCompanions(session, BinaryPrimitives.ReadInt32BigEndian(request[6..]), response, world, repository);
            case GameOpcode.GameSync when request.Length == 10:
                OnScene(session, BinaryPrimitives.ReadInt32BigEndian(request[6..]), world);
                break;
            case GameOpcode.MovementShort when request.Length >= 12:
            case GameOpcode.MovementFull when request.Length >= 12:
                OnMovement(session, request, opcode);
                break;
            case GameOpcode.CompanionMovement or GameOpcode.CompanionState or GameOpcode.CompanionAction when PeerCompanions.Shown:
                OnCompanionMovement(session, request, opcode);
                break;
            case GameOpcode.CompanionCommand when PeerMounts.Relayed:
                OnMount(session, response);
                break;
            case GameOpcode.ChatSend:
                OnChat(session, request, response, repository);
                break;
            case GameOpcode.Login:
                OnLogin(session);
                break;
        }
        return response;
    }

    private static void OnLogin(GameSessionContext session)
    {
        lock (Gate)
        {
            if (Entries.TryGetValue(session.ConnectionId, out var entry))
            {
                entry.AccountId = session.AccountId;
                entry.CharacterId = session.CharacterId;
                entry.SceneKey = 0;
            }
        }
    }

    private static void OnScene(GameSessionContext session, int sceneKey, WorldSnapshot world)
    {
        if (session.CurrentSceneKey != sceneKey || session.PendingSceneKey != 0 ||
            !world.TryGetScene(sceneKey, out var scene))
            return;
        var shared = scene.Kind == SceneKind.Generic;
        Entry? entry;
        List<Entry> left, arrived;
        int previous;
        lock (Gate)
        {
            if (!Entries.TryGetValue(session.ConnectionId, out entry))
                return;
            entry.AccountId = session.AccountId;
            entry.CharacterId = session.CharacterId;
            previous = entry.SceneKey;
            entry.SceneKey = shared ? sceneKey : 0;
            entry.Pose = session.LastPosition is { X: 0, Z: 0 } ? session.Spawn : session.LastPosition;
            left = previous != 0 && previous != entry.SceneKey ? Visible(previous, session.ConnectionId) : [];
            arrived = entry.SceneKey != 0 ? Visible(entry.SceneKey, session.ConnectionId) : [];
            if (PeerInterest.Active) PeerInterest.Entered(session.ConnectionId, entry.Send, entry.EntityId, entry.SceneKey, arrived.Select(item => item.EntityId).ToArray());
        }
        if (left.Count > 0)
            Push(left, [GameWireCodec.BuildEntityRemoval(entry.EntityId)], $"peer {entry.EntityId:X} left 0x{previous:X8}");
        if (arrived.Count > 0)
            Push(arrived, [BuildSpawn(entry.EntityId)], $"peer {entry.EntityId:X} entered 0x{entry.SceneKey:X8}");
    }

    private static void OnMovement(GameSessionContext session, ReadOnlySpan<byte> request, GameOpcode opcode)
    {
        var x = BinaryPrimitives.ReadInt16BigEndian(request[6..]);
        var z = BinaryPrimitives.ReadInt16BigEndian(request[8..]);
        var height = request[10];
        var heading = request[11];
        var speed = opcode == GameOpcode.MovementFull && request.Length >= 14
            ? BinaryPrimitives.ReadUInt16BigEndian(request[12..])
            : (ushort)0;
        Entry? entry;
        List<Entry> watchers;
        lock (Gate)
        {
            if (!Entries.TryGetValue(session.ConnectionId, out entry) || entry.SceneKey == 0)
                return;
            entry.Pose = new SceneSpawn(x, z, height, heading);
            watchers = Visible(entry.SceneKey, session.ConnectionId);
        }
        if (watchers.Count == 0) return;
        if (PeerStops.Relayed) Push(watchers, [PeerStops.Relay(entry.EntityId, entry.Pose, opcode == GameOpcode.MovementShort, speed)], null); else
        Push(watchers, [BuildWalk(entry.EntityId, entry.Pose, (short)Math.Min((int)speed, short.MaxValue))], null);
    }

    /// <summary>The spoken line reaches the others in the scene under the speaker's name.</summary>
    private static void OnChat(GameSessionContext session, ReadOnlySpan<byte> request, GameProtocolResult response,
        IGameRepository repository)
    {
        var spoken = response.Frames.SelectMany(frame => frame.Packets)
            .Where(packet => packet.Length >= 2 &&
                (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(packet) == GameOpcode.ChatDisplay)
            .ToArray();
        if (spoken.Length == 0) return;
        var message = ChatMessage(request);
        List<Entry> listeners;
        Entry? speaker;
        lock (Gate)
        {
            if (!Entries.TryGetValue(session.ConnectionId, out speaker) || speaker.SceneKey == 0)
                return;
            listeners = Visible(speaker.SceneKey, session.ConnectionId);
        }
        if (listeners.Count == 0) return;
        var name = repository.GetCharacter(speaker.AccountId, speaker.CharacterId)?.Name;
        var heard = string.IsNullOrEmpty(name) || message.Length == 0
            ? spoken
            : [GameWireCodec.BuildChatDisplay(0, $"{Login.CharacterNames.Wire(name)}: {message}")];
        Push(listeners, heard, $"chat to {listeners.Count} peer(s)");
    }

    /// <summary>The text of a 0501 request: opcode, sequence, then the null-terminated line.</summary>
    private static string ChatMessage(ReadOnlySpan<byte> request)
    {
        if (request.Length <= 6) return string.Empty;
        var body = request[6..];
        var terminator = body.IndexOf((byte)0);
        if (terminator >= 0) body = body[..terminator];
        return body.Length == 0 ? string.Empty : Encoding.UTF8.GetString(body);
    }

    /// <summary>680E for a peer: the reported point, its own height and heading, and the speed the mover reported.</summary>
    public static byte[] BuildWalk(int entityId, SceneSpawn pose, short speed)
    {
        ArgumentNullException.ThrowIfNull(pose);
        if (entityId is < FirstEntityId or > LastEntityId)
            throw new ArgumentOutOfRangeException(nameof(entityId));
        if (speed < 0)
            throw new ArgumentOutOfRangeException(nameof(speed));
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(0x680E);
        writer.WriteInt32(entityId);
        writer.WriteInt16(pose.X);
        writer.WriteInt16(pose.Z);
        writer.WriteByte(pose.Height);
        writer.WriteByte(pose.Heading);
        writer.WriteInt16(speed);
        return writer.ToArray();
    }

    /// <summary>680F: the opcode and the entity id.</summary>
    public static byte[] BuildSpawn(int entityId)
    {
        if (entityId is < FirstEntityId or > LastEntityId)
            throw new ArgumentOutOfRangeException(nameof(entityId));
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(0x680F);
        writer.WriteInt32(entityId);
        return writer.ToArray();
    }

    private static void Push(IReadOnlyList<Entry> targets, IReadOnlyList<byte[]> packets, string? note)
    {
        if (targets.Count == 0 || packets.Count == 0) return;
        if (GamePushQueue.Active && GamePushQueue.TryDeliver(targets.Select(target => (target.Session.ConnectionId, target.Send, target.SceneKey)).ToArray(), packets, note)) return;
        foreach (var target in targets)
        {
            var send = target.Send;
            _ = Task.Run(async () =>
            {
                try { await send(packets); }
                catch (Exception exception) when (exception is IOException or ObjectDisposedException or
                    OperationCanceledException or InvalidOperationException)
                {
                    // The peer's connection went away between the lookup and the push.
                }
            });
        }
        if (note is not null)
            ConsoleLog.Info($"Game: {note}, {targets.Count} connection(s) notified.");
    }

    private static GameProtocolResult OnSceneWithCompanions(GameSessionContext session, int sceneKey, GameProtocolResult response,
        WorldSnapshot world, IGameRepository repository)
    {
        if (session.CurrentSceneKey != sceneKey || session.PendingSceneKey != 0 ||
            !world.TryGetScene(sceneKey, out var scene))
            return response;
        var shared = scene.Kind == SceneKind.Generic;
        var built = shared ? PeerCompanions.Build(session, sceneKey, repository) : null;
        Entry? entry;
        List<Entry> left, arrived;
        int previous;
        PeerCompanions.Body? before, after;
        int[] companions;
        lock (Gate)
        {
            if (!Entries.TryGetValue(session.ConnectionId, out entry))
                return response;
            entry.AccountId = session.AccountId;
            entry.CharacterId = session.CharacterId;
            previous = entry.SceneKey;
            entry.SceneKey = shared ? sceneKey : 0;
            entry.Pose = session.LastPosition is { X: 0, Z: 0 } ? session.Spawn : session.LastPosition;
            before = entry.Companion;
            after = entry.SceneKey != 0 ? built?.Of(entry.EntityId) : null;
            entry.Companion = after;
            entry.Mounted = PeerMounts.Linked && after is not null && session.Mounted;
            left = previous != 0 && previous != entry.SceneKey ? Visible(previous, session.ConnectionId) : [];
            arrived = entry.SceneKey != 0 ? Visible(entry.SceneKey, session.ConnectionId) : [];
            if (PeerInterest.Active) PeerInterest.Entered(session.ConnectionId, entry.Send, entry.EntityId, entry.SceneKey, arrived.Select(item => item.EntityId).ToArray());
            companions = [.. arrived.Where(item => item.Companion is not null).Select(item => item.Companion!.Id)];
        }
        if (left.Count > 0)
            Push(left, [PeerCompanions.Removal(entry.EntityId, before)], PeerCompanions.Note(entry.EntityId, "left", previous, before));
        if (arrived.Count > 0)
        {
            if (previous == entry.SceneKey && before is not null && after is null)
                Push(arrived, [GameWireCodec.BuildEntityRemoval(before.Id)], $"companion 0x{before.Id:X8} left 0x{entry.SceneKey:X8}");
            Push(arrived, PeerCompanions.Arrival(entry.EntityId, after), PeerCompanions.Note(entry.EntityId, "entered", entry.SceneKey, after));
        }
        return PeerCompanions.Announce(response, entry.SceneKey, companions);
    }

    private static void OnCompanionMovement(GameSessionContext session, ReadOnlySpan<byte> request, GameOpcode opcode)
    {
        if (!PeerCompanions.TryRead(opcode, request, out var move) || session.PendingSceneKey != 0 ||
            session.Riding.Position != move.Animal)
            return;
        Entry? entry;
        List<Entry> watchers;
        lock (Gate)
        {
            if (!Entries.TryGetValue(session.ConnectionId, out entry) || entry.SceneKey == 0 || entry.Companion is not { } companion)
                return;
            entry.Companion = companion with { Pose = move.Animal };
            if (move.Player is { } player)
                entry.Pose = player;
            watchers = Visible(entry.SceneKey, session.ConnectionId);
        }
        if (watchers.Count == 0) return;
        Push(watchers, PeerCompanions.Relay(entry.EntityId, move), null);
    }

    private static bool CompanionRecord(GameSessionContext session, GameOpcode opcode, int sequence, int companionId,
        out GameProtocolResult result)
    {
        var owner = PeerCompanions.OwnerOf(companionId);
        PeerCompanions.Body? companion;
        lock (Gate)
        {
            companion = Entries.Values.FirstOrDefault(entry => entry.EntityId == owner &&
                entry.SceneKey == session.CurrentSceneKey && entry.SceneKey != 0 &&
                entry.Session.ConnectionId != session.ConnectionId)?.Companion;
        }
        result = GameProtocolResult.One(PeerCompanions.Record(opcode, sequence, companionId, companion));
        return true;
    }

    private static void OnMount(GameSessionContext session, GameProtocolResult response)
    {
        if (!PeerMounts.TryAccepted(response, out var mount))
            return;
        Entry? entry;
        List<Entry> watchers;
        lock (Gate)
        {
            if (!Entries.TryGetValue(session.ConnectionId, out entry) || entry.SceneKey == 0 || entry.Companion is not { } companion)
                return;
            entry.Mounted = mount.Mode == PeerMounts.Mounting;
            entry.Pose = mount.Pose;
            entry.Companion = companion with { Pose = mount.Pose };
            watchers = Visible(entry.SceneKey, session.ConnectionId);
        }
        if (watchers.Count == 0) return;
        Push(watchers, [PeerMounts.Relay(entry.EntityId, mount)], PeerMounts.Note(entry.EntityId, mount, entry.SceneKey));
    }

    /// <summary>
    /// A mount given back after a scene change (<see cref="GameSessionContext.RemountOnSync"/>): the rider's own 682E of mode 1 without a
    /// 033F.
    /// </summary>
    internal static void Remounted(GameSessionContext session, GameProtocolResult attach)
    {
        if (Enabled && PeerMounts.Relayed)
            OnMount(session, attach);
    }

    private static bool MountRecord(GameSessionContext session, int sequence, int entityId, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        var animal = PeerCompanions.IsCompanion(entityId);
        if (!animal && entityId is < FirstEntityId or > LastEntityId)
            return false;
        var body = animal ? PeerCompanions.OwnerOf(entityId) : entityId;
        SceneSpawn pose;
        PeerCompanions.Body companion;
        lock (Gate)
        {
            var rider = Entries.Values.FirstOrDefault(entry => entry.EntityId == body &&
                entry.SceneKey == session.CurrentSceneKey && entry.SceneKey != 0 &&
                entry.Session.ConnectionId != session.ConnectionId);
            if (rider is null || !rider.Mounted || rider.Companion is not { } shown)
                return false;
            pose = rider.Pose;
            companion = shown;
        }
        result = GameProtocolResult.One(animal
            ? PeerMounts.Link(PeerCompanions.Record(GameOpcode.EntityPosition, sequence, entityId, companion with { Pose = pose }), PeerMounts.AnimalLink)
            : PeerMounts.Link(GameWireCodec.BuildEntityPosition(sequence, entityId, pose, applyCompanionOffset: false), PeerMounts.RiderLink));
        return true;
    }

    /// <summary>Hook: forgets every connection.</summary>
    public static void Reset()
    {
        lock (Gate)
        {
            Entries.Clear();
            _nextEntityId = FirstEntityId;
        }
    }

    /// <summary>Whether a shout waiting in the connection's queue still finds it where a shout goes.</summary>
    internal static bool CanReceiveTownShout(long connectionId)
    {
        lock (Gate)
            return Entries.TryGetValue(connectionId, out var entry) && entry.SceneKey != 0 && entry.AccountId > 0 && entry.CharacterId > 0 &&
                entry.Session.PendingSceneKey == 0 && entry.Session.CurrentSceneKey == entry.SceneKey;
    }

}
