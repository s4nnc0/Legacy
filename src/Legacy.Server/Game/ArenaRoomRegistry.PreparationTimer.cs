using System.Buffers.Binary;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Game;

public static partial class ArenaRoomRegistry
{
    private static volatile RoomPreparationTestingRule _roomPreparation = RoomPreparationTestingRule.Legacy;
    public static RoomPreparationTestingRule RoomPreparation => _roomPreparation;
    internal static bool TimedPreparation => RoomPreparation == RoomPreparationTestingRule.Timed;

    public static void UseRoomPreparation(RoomPreparationTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new ArgumentOutOfRangeException(nameof(rule));
        _roomPreparation = rule;
    }

    // Client 0803 writes the selected seconds to both fields (wire 14 and 18).
    internal static int InitialPreparationTimer(ReadOnlySpan<byte> request) =>
        TimedPreparation && request.Length >= 22 &&
        BinaryPrimitives.ReadInt32BigEndian(request[14..]) == 1800 &&
        BinaryPrimitives.ReadInt32BigEndian(request[18..]) == 1800
            ? 1801 : ArenaWireCodec.WaitingTimer;

    private static int InitialPreparationTimer(Room room) =>
        room.Configuration.Length >= ArenaWireCodec.TimerOffset + 4 &&
        BinaryPrimitives.ReadInt32BigEndian(room.Configuration.AsSpan(ArenaWireCodec.TimerOffset)) == 1801
            ? 1801 : ArenaWireCodec.WaitingTimer;

    // The first player entering preparation starts the shared clock, never a later join or Ready.
    internal static void ArmPreparation(Room room)
    {
        if (!TimedPreparation) return;
        using (LockProbe.Hold(Gate, LockProbe.Site.Rooms))
        {
            if (room.Phase != RoomPhase.Open || !Rooms.TryGetValue(room.Id, out var current) ||
                !ReferenceEquals(current, room) || room.PreparationDeadline != 0)
                return;
            ResetPreparationDeadline(room);
        }
        ConsoleLog.Info($"Game: Arena room 0x{room.Id:X8} preparation timer: {InitialPreparationTimer(room) - 1} seconds.");
    }

    private static void ResetPreparationDeadline(Room room)
    {
        if (TimedPreparation)
            Interlocked.Exchange(ref room.PreparationDeadline,
                Environment.TickCount64 + (InitialPreparationTimer(room) - 1) * 1000L);
    }

    // Read without the registry lock: serialized room pushes have their own gate.
    internal static int PreparationTimer(Room room)
    {
        if (!TimedPreparation) return ArenaWireCodec.WaitingTimer;
        var deadline = Interlocked.Read(ref room.PreparationDeadline);
        if (deadline == 0) return InitialPreparationTimer(room);
        var milliseconds = Math.Max(0L, deadline - Environment.TickCount64);
        return 1 + (int)Math.Min(InitialPreparationTimer(room) - 1, (milliseconds + 999) / 1000);
    }

    internal static bool PreparationExpired(Room room)
    {
        var deadline = Interlocked.Read(ref room.PreparationDeadline);
        return TimedPreparation && deadline != 0 && Environment.TickCount64 >= deadline;
    }

    // Reuse the one existing sweeper; no delayed task per waiting room.
    internal static IReadOnlyList<Room> ExpiredPreparationRooms()
    {
        if (!TimedPreparation) return [];
        using (LockProbe.Hold(Gate, LockProbe.Site.Rooms))
            return Rooms.Values.Where(room => room.Phase == RoomPhase.Open && PreparationExpired(room)).ToArray();
    }

    internal static byte[] ConfigurationForClient(Room room)
    {
        var configuration = ArenaWireCodec.ForClient(room.Configuration);
        if (TimedPreparation)
            BinaryPrimitives.WriteInt32BigEndian(configuration.AsSpan(ArenaWireCodec.TimerOffset),
                room.Phase == RoomPhase.Open ? PreparationTimer(room) : ArenaWireCodec.CountdownTimer);
        return configuration;
    }
}
