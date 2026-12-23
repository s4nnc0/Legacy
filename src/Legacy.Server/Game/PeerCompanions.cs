using System.Buffers.Binary;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Persistence;
using Legacy.Server.Protocol;
using Legacy.Server.World;

namespace Legacy.Server.Game;

/// <summary><see cref="PeerCompanionsTestingRule"/>: whether another player's animal reaches the others of its Generic scene.</summary>
public static class PeerCompanions
{
    /// <summary>The class byte of an animal's body (classes 4..11; 0x04000100 is the client's own).</summary>
    public const int CompanionClass = 0x04000000;

    /// <summary>The span of one "Peer companions" line.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(60);

    private const int OwnerMask = 0x00FFFFFF;
    private const ushort Walk = 0x680E, Spawn = 0x680F;

    private static readonly object TimerGate = new();
    private static volatile PeerCompanionsTestingRule _rule = PeerCompanionsTestingRule.Off;
    private static ITimer? _summaryTimer;
    private static int _exitHooked;
    private static long _shown, _moves, _stops, _removed, _records, _summaryFailures;

    /// <summary>
    /// The animal of one body as the others are given it: its id (0x04000000 | the body's id), the 03:0F and 03:30 its owner's client got
    /// for 0x04000100 (sequence 0), and its last pose.
    /// </summary>
    internal sealed record Body(int Id, byte[] Info, byte[] Appearance, SceneSpawn Pose)
    {
        /// <summary>The same records as the animal of body <paramref name="entityId"/>.</summary>
        public Body Of(int entityId) => this with { Id = IdFor(entityId) };
    }

    /// <summary>One report of the owner's client about its animal.</summary>
    internal readonly record struct Move(GameOpcode Opcode, SceneSpawn Animal, ushort AnimalSpeed, SceneSpawn? Player, ushort PlayerSpeed);

    public static PeerCompanionsTestingRule Rule => _rule;

    /// <summary>The first test of every hook: false under off.</summary>
    public static bool Shown => _rule == PeerCompanionsTestingRule.Shown;

    internal static TimeProvider Timers { get; set; } = TimeProvider.System;

    /// <summary>The rule of every scene entry afterwards; a number outside the enum is refused and the rule stays.</summary>
    public static void Use(PeerCompanionsTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.peerCompanions must be off or shown; the configuration gives {rule:D}.");
        var shown = rule == PeerCompanionsTestingRule.Shown;
        lock (TimerGate)
        {
            _rule = rule;
            if (shown)
                _summaryTimer ??= Timers.CreateTimer(static _ => SummaryFromTimer(), null, Window, Window);
            else if (_summaryTimer is { } timer)
            {
                _summaryTimer = null;
                timer.Dispose();
            }
        }
        // The last window's counts at a stop of the process instead of losing up to a minute (registered once).
        if (shown && Interlocked.Exchange(ref _exitHooked, 1) == 0)
            ExitSummaries.Register("peer companions/min", Flush);
        if (!shown)
            Flush();
    }

    /// <summary>The start line's text.</summary>
    public static string StartLine() =>
        $"Peer companions: {_rule} (" + (Shown
            ? "the animal that follows a player in a Generic scene is its own body 0x04000000 | the player's id for the others " +
              "there: its 680F goes with the player's when the player enters, and in the 030A frame of a player who enters " +
              "where it is; its 03:0F and 03:30 / 03:11 are the bytes its owner's client got for 0x04000100, its 03:10 its last " +
              "pose with both trailing bytes 0 (no rider link); its 033A reaches them as 680E, its 033B as " +
              "680D under peerStops stop and as 680E of speed 0 otherwise, a 033C as 680E of the player and of the animal; " +
              "one 6810 takes both away when the player leaves; " +
              $"one \"Peer companions\" line every {Window.TotalSeconds:0} s with the counts"
            : "another player's animal is not sent: the others have no body for it") + ").";

    /// <summary>Whether an id is another player's animal: class 4, the low 24 bits a player's id (0x200..0xFFFF).</summary>
    public static bool IsCompanion(int id) =>
        (id & ~OwnerMask) == CompanionClass && (id & OwnerMask) is >= ScenePresence.FirstEntityId and <= ScenePresence.LastEntityId;

    /// <summary>The animal of a player's body: 0x04000000 | its id.</summary>
    public static int IdFor(int entityId)
    {
        if (entityId is < ScenePresence.FirstEntityId or > ScenePresence.LastEntityId)
            throw new ArgumentOutOfRangeException(nameof(entityId));
        return CompanionClass | entityId;
    }

    /// <summary>The body an animal follows: the low 24 bits of its id.</summary>
    public static int OwnerOf(int companionId) => companionId & OwnerMask;

    /// <summary>680F of an animal: the opcode and its id.</summary>
    public static byte[] BuildSpawn(int companionId)
    {
        Guard(companionId);
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(Spawn);
        writer.WriteInt32(companionId);
        return writer.ToArray();
    }

    /// <summary>680E of an animal: id, point, height, heading and speed, as <see cref="ScenePresence.BuildWalk"/> for a player.</summary>
    public static byte[] BuildWalk(int companionId, SceneSpawn pose, short speed)
    {
        ArgumentNullException.ThrowIfNull(pose);
        Guard(companionId);
        if (speed < 0)
            throw new ArgumentOutOfRangeException(nameof(speed));
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(Walk);
        writer.WriteInt32(companionId);
        writer.WriteInt16(pose.X);
        writer.WriteInt16(pose.Z);
        writer.WriteByte(pose.Height);
        writer.WriteByte(pose.Heading);
        writer.WriteInt16(speed);
        return writer.ToArray();
    }

    /// <summary>680D of an animal: id, point, height, heading, as <see cref="PeerStops.BuildStop"/>.</summary>
    public static byte[] BuildStop(int companionId, SceneSpawn pose)
    {
        ArgumentNullException.ThrowIfNull(pose);
        Guard(companionId);
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(PeerStops.StopOpcode);
        writer.WriteInt32(companionId);
        writer.WriteInt16(pose.X);
        writer.WriteInt16(pose.Z);
        writer.WriteByte(pose.Height);
        writer.WriteByte(pose.Heading);
        return writer.ToArray();
    }

    /// <summary>On the owner's read loop, before ScenePresence's lock.</summary>
    internal static Body? Build(GameSessionContext session, int sceneKey, IGameRepository repository)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(repository);
        const int own = LieutenantHouse.CompanionEntityId;
        if (!session.Lieutenants.IsActiveInScene(own, sceneKey))
            return null;
        byte[] info, appearance;
        try
        {
            var character = PeerRecords.Reader(repository).GetCharacter(session.AccountId, session.CharacterId);
            if (character is null)
                return null;
            info = GameWireCodec.BuildEntityInfo(0, own, character, session.Lieutenants);
            appearance = GameWireCodec.BuildEntityAppearance(GameOpcode.EntityAppearance, 0, own, character, session.Lieutenants);
        }
        catch (Exception exception) when (!IsFatal(exception))
        {
            LastChance.GuardedLine(error: false, $"Game[{session.ConnectionId}] Peer companions: the animal of character " +
                $"{session.CharacterId} was not built ({exception.GetType().Name}: {exception.Message.Split('\n')[0].Trim()}); " +
                "the player enters without it, as under off.");
            return null;
        }
        var player = session.LastPosition is { X: 0, Z: 0 } ? session.Spawn : session.LastPosition;
        var pose = session.Riding.Position ??
            player with { X = (short)Math.Clamp(player.X + session.Lieutenants.XOffsetFor(own), short.MinValue, short.MaxValue) };
        return new Body(0, info, appearance, pose);
    }

    /// <summary>The push of a body that enters a scene: its 680F, and its animal's behind it when it has one there.</summary>
    internal static byte[][] Arrival(int entityId, Body? companion)
    {
        if (companion is null)
            return [ScenePresence.BuildSpawn(entityId)];
        Interlocked.Increment(ref _shown);
        return [ScenePresence.BuildSpawn(entityId), BuildSpawn(companion.Id)];
    }

    /// <summary>The 6810 of a body that leaves a scene: its id, and its animal's when it had one there.</summary>
    internal static byte[] Removal(int entityId, Body? companion)
    {
        if (companion is null)
            return GameWireCodec.BuildEntityRemoval(entityId);
        Interlocked.Increment(ref _removed);
        return GameWireCodec.BuildEntityRemoval(entityId, companion.Id);
    }

    /// <summary>The log note of an entry or a departure, naming the animal when it goes with the body.</summary>
    internal static string Note(int entityId, string what, int sceneKey, Body? companion) =>
        $"peer {entityId:X} {what} 0x{sceneKey:X8}" + (companion is null ? "" : $" with its companion 0x{companion.Id:X8}");

    /// <summary>
    /// The 030A answer of a connection that entered <paramref name="sceneKey"/>, with a 680F for each animal of the bodies registered there
    /// with it, behind the frame's packets.
    /// </summary>
    internal static GameProtocolResult Announce(GameProtocolResult response, int sceneKey, int[] companions)
    {
        ArgumentNullException.ThrowIfNull(response);
        ArgumentNullException.ThrowIfNull(companions);
        if (companions.Length == 0 || response.Frames.Count == 0 || response.Frames[0].Packets.Count == 0)
            return response;
        var sync = response.Frames[0].Packets[0];
        if (sync.Length < 14 || BinaryPrimitives.ReadUInt16BigEndian(sync) != (ushort)GameOpcode.GameSync ||
            BinaryPrimitives.ReadInt32BigEndian(sync.AsSpan(6)) != 0 || BinaryPrimitives.ReadInt32BigEndian(sync.AsSpan(10)) != sceneKey)
            return response;
        Interlocked.Add(ref _shown, companions.Length);
        var frame = response.Frames[0];
        return new([frame with { Packets = [.. frame.Packets, .. companions.Select(BuildSpawn)] }, .. response.Frames.Skip(1)]);
    }

    /// <summary>The answer to one record request for an animal.</summary>
    internal static byte[] Record(GameOpcode opcode, int sequence, int companionId, Body? companion)
    {
        if (companion is null)
            return opcode switch
            {
                GameOpcode.EntityInfo => GameWireCodec.BuildEntityInfoFailure(sequence, companionId),
                GameOpcode.EntityPosition => GameWireCodec.BuildEntityPosition(sequence, companionId,
                    new SceneSpawn(0, 0, CityNpcRoster.GroundSnapHeight, 0), -1),
                _ => GameWireCodec.BuildEntityAppearanceFailure(opcode, sequence, companionId),
            };
        Interlocked.Increment(ref _records);
        return opcode switch
        {
            GameOpcode.EntityInfo => Stamp(companion.Info, opcode, sequence, companionId),
            GameOpcode.EntityPosition => Position(sequence, companionId, companion.Pose),
            _ => Stamp(companion.Appearance, opcode, sequence, companionId),
        };
    }

    /// <summary>
    /// A report of the owner's client about its animal, when its length is the client's (033A 18, 033B 13, 033C 26 bytes with the opcode).
    /// </summary>
    internal static bool TryRead(GameOpcode opcode, ReadOnlySpan<byte> request, out Move move)
    {
        move = default;
        switch (opcode)
        {
            case GameOpcode.CompanionMovement when request.Length == 18:
                move = new Move(opcode, Pose(request[6..]), BinaryPrimitives.ReadUInt16BigEndian(request[12..]), null, 0);
                return true;
            case GameOpcode.CompanionState when request.Length == 13:
                move = new Move(opcode, Pose(request[6..]), 0, null, 0);
                return true;
            case GameOpcode.CompanionAction when request.Length == 26:
                move = new Move(opcode, Pose(request[14..]), BinaryPrimitives.ReadUInt16BigEndian(request[20..]),
                    Pose(request[6..]), BinaryPrimitives.ReadUInt16BigEndian(request[12..]));
                return true;
            default:
                return false;
        }
    }

    /// <summary>What one report of the owner's client reaches the others as.</summary>
    internal static IReadOnlyList<byte[]> Relay(int entityId, Move move)
    {
        var companionId = IdFor(entityId);
        switch (move.Opcode)
        {
            case GameOpcode.CompanionState:
                Interlocked.Increment(ref _stops);
                return [PeerStops.Relayed ? BuildStop(companionId, move.Animal) : BuildWalk(companionId, move.Animal, 0)];
            case GameOpcode.CompanionAction when move.Player is { } player:
                Interlocked.Increment(ref _moves);
                return [ScenePresence.BuildWalk(entityId, player, Cap(move.PlayerSpeed)), BuildWalk(companionId, move.Animal, Cap(move.AnimalSpeed))];
            default:
                Interlocked.Increment(ref _moves);
                return [BuildWalk(companionId, move.Animal, Cap(move.AnimalSpeed))];
        }
    }

    /// <summary>The counts since the last line as one line, when anything was counted; then a new window.</summary>
    internal static void Flush()
    {
        var shown = Interlocked.Exchange(ref _shown, 0);
        var moves = Interlocked.Exchange(ref _moves, 0);
        var stops = Interlocked.Exchange(ref _stops, 0);
        var removed = Interlocked.Exchange(ref _removed, 0);
        var records = Interlocked.Exchange(ref _records, 0);
        var failures = Interlocked.Exchange(ref _summaryFailures, 0);
        if (shown == 0 && moves == 0 && stops == 0 && removed == 0 && records == 0 && failures == 0)
            return;
        ConsoleLog.Info($"Peer companions: {shown} shown, {moves} moves, {stops} stops, {removed} removed, {records} records" +
            (failures > 0 ? $", {failures} summaries not written" : "") + " (peerCompanions).");
    }

    private static void SummaryFromTimer()
    {
        try
        {
            Flush();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Interlocked.Increment(ref _summaryFailures);
            LastChance.GuardedLine(error: false, $"Peer companions summary not written: {exception.GetType().Name}: {exception.Message}");
        }
    }

    /// <summary>
    /// The exceptions the packet boundary never keeps (the list of PacketFaults): a cancellation, a disposed object, no memory, no stack,
    /// anywhere in the chain or in an aggregate.
    /// </summary>
    internal static bool IsFatal(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is OperationCanceledException or ObjectDisposedException or OutOfMemoryException or
                InsufficientExecutionStackException)
                return true;
            if (current is AggregateException aggregate)
                return aggregate.InnerExceptions.Any(IsFatal);
        }
        return false;
    }

    private static void Guard(int companionId)
    {
        if (!IsCompanion(companionId))
            throw new ArgumentOutOfRangeException(nameof(companionId));
    }

    private static short Cap(ushort speed) => (short)Math.Min((int)speed, short.MaxValue);

    private static SceneSpawn Pose(ReadOnlySpan<byte> at) =>
        new(BinaryPrimitives.ReadInt16BigEndian(at), BinaryPrimitives.ReadInt16BigEndian(at[2..]), at[4], at[5]);

    /// <summary>03:10 of an animal: result 0, its id, its pose, then the motion id 0 and the link bits 0.</summary>
    private static byte[] Position(int sequence, int companionId, SceneSpawn pose)
    {
        var packet = GameWireCodec.BuildEntityPosition(sequence, companionId, pose, 0, null, applyCompanionOffset: false);
        packet[^2] = 0;
        packet[^1] = 0;
        return packet;
    }

    /// <summary>A record built for 0x04000100 with this opcode, sequence and id: opcode at 0, sequence at 2, id at 10.</summary>
    private static byte[] Stamp(byte[] template, GameOpcode opcode, int sequence, int companionId)
    {
        var packet = template.ToArray();
        BinaryPrimitives.WriteUInt16BigEndian(packet, (ushort)opcode);
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(2), sequence);
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(10), companionId);
        return packet;
    }
}
