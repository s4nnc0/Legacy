using System.Buffers.Binary;

namespace Legacy.Server.Battle;

public readonly record struct ClientCombatEvent(
    byte EventId,
    byte AttackerRole,
    byte TargetRole);

// Raw Legacy action-state fields.
public readonly record struct ClientActionEvent(
    byte EventId, byte Role, ushort X, ushort Height, ushort Z,
    ushort Heading, byte Flags, byte Motion, byte MotionPhase,
    uint ActionValue, byte PreviousMotion, byte PreviousMotionPhase);

public readonly record struct ClientPositionEvent(byte Role, ushort X, ushort Z);

// The fields that follow the role pair of a hit report: the attacker's motion when it struck (8 bits; a melee hit's), a counter, a kind
// (2), the attack id and flags (8).
public readonly record struct ClientHitDetail(byte Motion, byte Counter, byte Kind, ushort AttackId, byte Flags)
{
    public const ushort NoAttack = 0x7FF;
}

// Event 18: the local actor stepped onto an item slot; the client has already removed it.
public readonly record struct ClientItemPickupEvent(byte Role, byte Slot, ushort X, ushort Height, ushort Z);

public enum ClientWorldObservationKind { Combat, Action, Position, ItemPickup, FlaskUpgrade, MusouRequest, SceneHit }

// Event 19: an actor of this client struck an intact scene object; the client waits for S2C event 46 to destroy it.
public readonly record struct ClientSceneHitEvent(byte Role, byte SceneObject);

public readonly record struct ClientWorldObservation
{
    private ClientWorldObservation(ClientWorldObservationKind kind, ClientCombatEvent combat,
        ClientActionEvent action, ClientPositionEvent position)
        => (Kind, Combat, Action, Position) = (kind, combat, action, position);

    public ClientWorldObservationKind Kind { get; }
    public ClientCombatEvent Combat { get; }
    public ClientActionEvent Action { get; }
    public ClientPositionEvent Position { get; }
    internal static ClientWorldObservation From(ClientCombatEvent value)
        => new(ClientWorldObservationKind.Combat, value, default, default);
    internal static ClientWorldObservation From(ClientActionEvent value)
        => new(ClientWorldObservationKind.Action, default, value, default);
    internal static ClientWorldObservation From(ClientPositionEvent value)
        => new(ClientWorldObservationKind.Position, default, default, value);
    public ClientItemPickupEvent ItemPickup { get; private init; }
    internal static ClientWorldObservation From(ClientItemPickupEvent value)
        => new(ClientWorldObservationKind.ItemPickup, default, default, default) { ItemPickup = value };
    internal static ClientWorldObservation FlaskUpgrade()
        => new(ClientWorldObservationKind.FlaskUpgrade, default, default, default);
    internal static ClientWorldObservation MusouRequest()
        => new(ClientWorldObservationKind.MusouRequest, default, default, default);
    public ClientSceneHitEvent SceneHit { get; private init; }
    public ClientHitDetail? HitDetail { get; private init; }
    internal static ClientWorldObservation From(ClientCombatEvent value, ClientHitDetail? detail)
        => new(ClientWorldObservationKind.Combat, value, default, default) { HitDetail = detail };
    internal static ClientWorldObservation From(ClientSceneHitEvent value)
        => new(ClientWorldObservationKind.SceneHit, default, default, default) { SceneHit = value };
}

public static class ClientWorldEventCodec
{
    public const int HeaderLength = 7;
    public const int MaximumPayloadLength = 0x1B8;

    private static readonly ushort[] EventBodyBitLengths =
    [
        0, 0, 882, 1, 6, 1, 0, 7, 7, 31, 160, 113, 113, 71, 135, 31, 10,
        7, 57, 15, 6, 2505, 2504, 20, 2312, 63, 64, 38, 0, 0, 7, 34, 32,
        80, 0, 0, 0, 0, 6, 1, 5, 0, 17, 0, 79, 1, 59, 28, 8, 8, 1, 6
    ];

    internal static ReadOnlySpan<ushort> SupportedEventBodyBitLengths => EventBodyBitLengths;

    public static bool TryReadEnvelope(
        ReadOnlySpan<byte> packet,
        out uint sequence,
        out ushort tick,
        out ReadOnlySpan<byte> payload)
    {
        sequence = 0;
        tick = 0;
        payload = default;
        if (packet.Length <= HeaderLength ||
            packet.Length > HeaderLength + MaximumPayloadLength ||
            packet[0] != 0x65)
        {
            return false;
        }
        sequence = BinaryPrimitives.ReadUInt32LittleEndian(packet[1..]);
        tick = BinaryPrimitives.ReadUInt16LittleEndian(packet[5..]);
        payload = packet[HeaderLength..];
        return true;
    }

    public static bool TryReadEvents(
        ReadOnlySpan<byte> payload,
        out List<ClientCombatEvent> events,
        out List<ClientActionEvent> actions,
        out List<ClientPositionEvent> positions)
    {
        events = [];
        actions = [];
        positions = [];
        if (!TryReadOrderedEvents(payload, out var observations))
            return false;
        foreach (var observation in observations)
        {
            switch (observation.Kind)
            {
                case ClientWorldObservationKind.Combat: events.Add(observation.Combat); break;
                case ClientWorldObservationKind.Action: actions.Add(observation.Action); break;
                case ClientWorldObservationKind.Position: positions.Add(observation.Position); break;
            }
        }
        return true;
    }

    // Preserve mixed movement/action/hit ordering for mission progression.
    public static bool TryReadOrderedEvents(ReadOnlySpan<byte> payload,
        out List<ClientWorldObservation> observations)
    {
        observations = [];
        if (payload.IsEmpty || payload.Length > MaximumPayloadLength)
            return false;
        var bitOffset = 0;
        var totalBits = payload.Length * 8;
        while (totalBits - bitOffset >= 6)
        {
            if (!TryReadBits(payload, ref bitOffset, 6, out var rawEventId))
                return Reject(observations);
            if (rawEventId == 0)
            {
                var paddingBits = totalBits - bitOffset;
                if (paddingBits >= 8)
                    return Reject(observations);
                if (paddingBits > 0 &&
                    (!TryReadBits(payload, ref bitOffset, paddingBits, out var padding) ||
                     padding != 0))
                {
                    return Reject(observations);
                }
                return true;
            }
            if (rawEventId >= EventBodyBitLengths.Length)
                return Reject(observations);
            var eventId = checked((byte)rawEventId);
            var bodyLength = EventBodyBitLengths[eventId];
            if (bodyLength > totalBits - bitOffset)
                return Reject(observations);
            if (eventId is 10 or 11 or 12)
            {
                var cursor = bitOffset;
                _ = TryReadBits(payload, ref cursor, 7, out var role);
                _ = TryReadBits(payload, ref cursor, 16, out var x);
                _ = TryReadBits(payload, ref cursor, 12, out var height);
                _ = TryReadBits(payload, ref cursor, 16, out var z);
                _ = TryReadBits(payload, ref cursor, 9, out var heading);
                _ = TryReadBits(payload, ref cursor, 4, out var flags);
                _ = TryReadBits(payload, ref cursor, 8, out var motion);
                _ = TryReadBits(payload, ref cursor, 8, out var phase);
                _ = TryReadBits(payload, ref cursor, 17, out var value);
                _ = TryReadBits(payload, ref cursor, 8, out var previous);
                _ = TryReadBits(payload, ref cursor, 8, out var previousPhase);
                if (x > 39999 || z > 39999 || height > 3599)
                    return Reject(observations);
                observations.Add(ClientWorldObservation.From(new ClientActionEvent(eventId, (byte)role,
                    (ushort)x, (ushort)height, (ushort)z, (ushort)heading,
                    (byte)flags, (byte)motion, (byte)phase, value,
                    (byte)previous, (byte)previousPhase)));
            }
            else if (eventId == 9)
            {
                var cursor = bitOffset;
                _ = TryReadBits(payload, ref cursor, 7, out var role);
                _ = TryReadBits(payload, ref cursor, 12, out var x);
                _ = TryReadBits(payload, ref cursor, 12, out var z);
                observations.Add(ClientWorldObservation.From(new ClientPositionEvent((byte)role, (ushort)x, (ushort)z)));
            }
            else if (eventId == 18)
            {
                var cursor = bitOffset;
                _ = TryReadBits(payload, ref cursor, 7, out var role);
                _ = TryReadBits(payload, ref cursor, 6, out var slot);
                _ = TryReadBits(payload, ref cursor, 16, out var x);
                _ = TryReadBits(payload, ref cursor, 12, out var height);
                _ = TryReadBits(payload, ref cursor, 16, out var z);
                observations.Add(ClientWorldObservation.From(new ClientItemPickupEvent((byte)role, (byte)slot,
                    (ushort)x, (ushort)height, (ushort)z)));
            }
            else if (eventId == 1)
            {
                observations.Add(ClientWorldObservation.FlaskUpgrade());
            }
            else if (eventId == 28)
            {
                observations.Add(ClientWorldObservation.MusouRequest());
            }
            else if (eventId == 19)
            {
                var cursor = bitOffset;
                _ = TryReadBits(payload, ref cursor, 7, out var role);
                _ = TryReadBits(payload, ref cursor, 8, out var sceneObject);
                observations.Add(ClientWorldObservation.From(new ClientSceneHitEvent((byte)role, (byte)sceneObject)));
            }
            var pairOffset = eventId switch
            {
                13 => 0,
                14 => 64,
                44 => 8,
                _ => -1
            };
            if (pairOffset >= 0)
            {
                var pairBitOffset = bitOffset + pairOffset;
                if (pairOffset + 14 > bodyLength ||
                    !TryReadBits(payload, ref pairBitOffset, 7, out var attacker) ||
                    !TryReadBits(payload, ref pairBitOffset, 7, out var target))
                {
                    return Reject(observations);
                }
                ClientHitDetail? detail = null;
                if (pairOffset + 47 <= bodyLength &&
                    TryReadBits(payload, ref pairBitOffset, 8, out var motion) &&
                    TryReadBits(payload, ref pairBitOffset, 4, out var counter) &&
                    TryReadBits(payload, ref pairBitOffset, 2, out var kind) &&
                    TryReadBits(payload, ref pairBitOffset, 11, out var attack) &&
                    TryReadBits(payload, ref pairBitOffset, 8, out var flags))
                    detail = new ClientHitDetail((byte)motion, (byte)counter, (byte)kind, (ushort)attack, (byte)flags);
                observations.Add(ClientWorldObservation.From(new ClientCombatEvent(
                    eventId,
                    checked((byte)attacker),
                    checked((byte)target)), detail));
            }
            bitOffset += bodyLength;
        }
        return Reject(observations);
    }

    private static bool TryReadBits(
        ReadOnlySpan<byte> source,
        ref int bitOffset,
        int bitCount,
        out uint value)
    {
        value = 0;
        if (bitCount is <= 0 or > 31 ||
            bitOffset < 0 ||
            bitOffset > source.Length * 8 - bitCount)
        {
            return false;
        }
        for (var index = 0; index < bitCount; index++)
        {
            var sourceBit = bitOffset + index;
            if (((source[sourceBit >> 3] >> (sourceBit & 7)) & 1) != 0)
                value |= 1u << index;
        }
        bitOffset += bitCount;
        return true;
    }

    private static bool Reject(List<ClientWorldObservation> observations)
    {
        observations.Clear();
        return false;
    }
}
