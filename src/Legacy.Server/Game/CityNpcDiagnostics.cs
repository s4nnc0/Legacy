using System.Buffers.Binary;
using System.Text;
using Legacy.Server.Diagnostics;
using Legacy.Server.World;

namespace Legacy.Server.Game;

public static class CityNpcDiagnostics
{
    // 0x0501 carries u32 sequence and a NUL-terminated UTF-8 message of at most 567 bytes, with nothing after the terminator.
    private const int ChatMessageLimit = 567;
    private const int MarkLabelLimit = 32;

    public static void Observe(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world)
    {
        if (Describe(session, packet, world) is { } description)
            ConsoleLog.Info(description);
    }

    public static string? Describe(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world)
    {
        if (session.AccountId <= 0 || session.CharacterId <= 0 || packet.Length < 2)
            return null;
        var opcode = (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(packet);
        if (opcode == GameOpcode.ChatSend)
            return DescribePositionMark(session, packet, world);
        if (packet.Length != 10 || opcode is not (GameOpcode.GameSync or GameOpcode.NpcInteraction))
            return null;
        var value = BinaryPrimitives.ReadInt32BigEndian(packet[6..]);
        var sceneKey = opcode == GameOpcode.GameSync ? value : session.CurrentSceneKey;
        if (!world.TryGetScene(sceneKey, out var scene)) return null;
        var prefix = $"Game[{session.ConnectionId}] city NPC audit: character={session.CharacterId}, " +
            $"scene={scene.Id}/0x{scene.Key:X8}, pending=0x{session.PendingSceneKey:X8}";
        if (opcode == GameOpcode.GameSync)
            return $"{prefix}, sync request, spawnScripts={scene.StaticNpcScripts.Count}, " +
                $"interactionBindings={scene.NpcInteractions.Count}.";
        var entry = scene.NpcInteractions.FirstOrDefault(candidate => candidate.Target == value);
        return $"{prefix}, target=0x{value:X8}, class=0x{(uint)value >> 24:X2}, " +
            $"task={entry?.ClientTask?.ToString() ?? "none"}, script={entry?.Script?.ToString() ?? "none"}.";
    }

    // A chat line sent while standing still labels the last self-reported transform (030C/030D).
    private static string? DescribePositionMark(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world)
    {
        if (packet.Length < 7 || packet.Length - 6 > ChatMessageLimit)
            return null;
        var body = packet[6..];
        if (body[^1] != 0 || body[..^1].IndexOf((byte)0) >= 0)
            return null;
        if (session.PendingSceneKey != 0 || !world.TryGetScene(session.CurrentSceneKey, out var scene) ||
            scene.Kind != SceneKind.Generic)
            return null;
        string message;
        try
        {
            message = new UTF8Encoding(false, true).GetString(body[..^1]);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
        var label = new string(message.Where(c => char.IsAsciiLetterOrDigit(c) || c is ' ' or '-' or '_')
            .Take(MarkLabelLimit).ToArray()).Trim();
        if (label.Length == 0)
            return null;
        var position = session.LastPosition;
        var source = position == session.Spawn ? "scene spawn, no movement reported" : "last movement report";
        return $"Game[{session.ConnectionId}] city position mark \"{label}\": character={session.CharacterId}, " +
            $"scene={scene.Id}/0x{scene.Key:X8}, x={position.X}, z={position.Z}, height={position.Height}, " +
            $"heading={position.Heading}, source={source}.";
    }
}
