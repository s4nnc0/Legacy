using System.Buffers.Binary;

namespace Legacy.Server.Battle.Scenario;

internal static partial class QuestBattleCodec
{
    /// <summary>The largest Life event 3 carries.</summary>
    internal const ushort SceneHealthMaximum = 0x640;

    /// <summary>Event 56's "no target".</summary>
    internal const ushort NoSceneTarget = 0x100;

    /// <summary>Event 3, a structure's Life.</summary>
    internal static byte[] BuildSceneHealth(int sequence, byte sceneObject, ushort life)
    {
        if (life > SceneHealthMaximum)
            throw new ArgumentOutOfRangeException(nameof(life), "Event 3: Life 0..0x640.");
        var packet = new byte[7 + 8];
        packet[0] = 0x65;
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(1), sequence);
        var cursor = 0;
        var payload = packet.AsSpan(7);
        Write(payload, ref cursor, 3, 7);
        Write(payload, ref cursor, sceneObject, 8);
        Write(payload, ref cursor, life, 11);
        return packet;
    }

    /// <summary>Event 56, the local participant's structure target.</summary>
    internal static byte[] BuildSceneTarget(int sequence, ushort sceneObject)
    {
        if (sceneObject > NoSceneTarget)
            throw new ArgumentOutOfRangeException(nameof(sceneObject), "Event 56: a scene object 0..0xFF or 0x100.");
        var packet = new byte[7 + 4];
        packet[0] = 0x65;
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(1), sequence);
        var cursor = 0;
        var payload = packet.AsSpan(7);
        Write(payload, ref cursor, 56, 7);
        Write(payload, ref cursor, sceneObject, 9);
        return packet;
    }
}
