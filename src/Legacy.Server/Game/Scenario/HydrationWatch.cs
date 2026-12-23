using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.World;

namespace Legacy.Server.Game.Scenario;

/// <summary>A diagnostic of a town scene's hydration under testing.progression retail.</summary>
public static class HydrationWatch
{
    /// <summary>The time after the 030A from which an announced id without 0310 is reported.</summary>
    public static readonly TimeSpan Late = TimeSpan.FromSeconds(5);

    /// <summary>The most ids a line names.</summary>
    private const int NamedIds = 8;

    private sealed class Watch(int scene, long announcedAt, IReadOnlyList<int> announced)
    {
        public int Scene { get; } = scene;
        public long AnnouncedAt { get; } = announcedAt;
        public HashSet<int> Announced { get; } = [.. announced];
        public Dictionary<int, int> Info { get; } = [];
        public HashSet<int> Positioned { get; } = [];
        public HashSet<int> Doubled { get; } = [];
        public bool LateReported { get; set; }
    }

    private static readonly ConditionalWeakTable<GameSessionContext, Watch> Watches = new();
    private static Func<long> _clock = static () => Environment.TickCount64;

    internal static void UseClock(Func<long>? clock) => _clock = clock ?? (static () => Environment.TickCount64);

    /// <summary>Observes one C2S and its final answer; returns the answer unchanged.</summary>
    public static GameProtocolResult Observe(GameSessionContext session, ReadOnlySpan<byte> request, GameProtocolResult response, WorldSnapshot world)
    {
        if (!ProgressionRules.Retail || session is null || response is null || world is null || request.Length < 2 ||
            session.AccountId <= 0 || session.CharacterId <= 0)
            return response!;
        var now = _clock();
        Watches.TryGetValue(session, out var watch);
        if (watch is not null)
            ReportLate(session, watch, now);
        var opcode = (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(request);
        if (opcode == GameOpcode.GameSync && request.Length == 10)
        {
            var key = BinaryPrimitives.ReadInt32BigEndian(request[6..]);
            if (!world.TryGetScene(key, out var scene) || scene.Kind != SceneKind.Generic || session.CurrentSceneKey != key)
                return response;
            var announced = Announced(request, response, key);
            var roster = CityNpcRoster.ForSession(session, key);
            if (roster.Count > 0 && announced.Count == 0)
                ConsoleLog.Warning($"Game[{session.ConnectionId}] hydration (retail): the 030A of {scene.Id} announced no entity although its roster " +
                    $"has {roster.Count} NPC(s); the client will not ask for them.");
            Watches.AddOrUpdate(session, new Watch(key, now, announced));
            return response;
        }
        if (watch is null || request.Length != 10 || opcode is not (GameOpcode.EntityInfo or GameOpcode.EntityPosition) ||
            session.CurrentSceneKey != watch.Scene || session.PendingSceneKey != 0)
            return response;
        var id = BinaryPrimitives.ReadInt32BigEndian(request[6..]);
        if (!watch.Announced.Contains(id))
            return response;
        var second = opcode == GameOpcode.EntityPosition
            ? !watch.Positioned.Add(id)
            : (watch.Info[id] = watch.Info.GetValueOrDefault(id) + 1) > 1;
        if (second && watch.Doubled.Add(id))
            ConsoleLog.Warning($"Game[{session.ConnectionId}] hydration (retail): entity 0x{id:X8} of 0x{watch.Scene:X8} asked for its " +
                $"0x{(ushort)opcode:X4} a second time in the same scene.");
        return response;
    }

    private static void ReportLate(GameSessionContext session, Watch watch, long now)
    {
        if (watch.LateReported || now - watch.AnnouncedAt < (long)Late.TotalMilliseconds || session.CurrentSceneKey != watch.Scene)
            return;
        watch.LateReported = true;
        var missing = watch.Announced.Where(id => !watch.Positioned.Contains(id)).ToArray();
        if (missing.Length == 0)
            return;
        ConsoleLog.Warning($"Game[{session.ConnectionId}] hydration (retail): {missing.Length} of {watch.Announced.Count} entities announced in " +
            $"0x{watch.Scene:X8} asked for no 0310 within {Late.TotalSeconds:0} s: " +
            string.Join(", ", missing.Take(NamedIds).Select(id => $"0x{id:X8}")) + (missing.Length > NamedIds ? ", ..." : string.Empty) + ".");
    }

    /// <summary>
    /// The ids of the 030A reply to <paramref name="request"/> (its first packet with the request's sequence and key); none otherwise.
    /// </summary>
    private static IReadOnlyList<int> Announced(ReadOnlySpan<byte> request, GameProtocolResult response, int key)
    {
        var sequence = BinaryPrimitives.ReadInt32BigEndian(request[2..]);
        foreach (var frame in response.Frames)
            foreach (var packet in frame.Packets)
            {
                if (packet.Length < 16 || BinaryPrimitives.ReadUInt16BigEndian(packet) != (ushort)GameOpcode.GameSync ||
                    BinaryPrimitives.ReadInt32BigEndian(packet.AsSpan(2)) != sequence || BinaryPrimitives.ReadInt32BigEndian(packet.AsSpan(10)) != key)
                    continue;
                var count = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(14));
                if (packet.Length < 16 + count * 4)
                    return [];
                var ids = new int[count];
                for (var index = 0; index < count; index++)
                    ids[index] = BinaryPrimitives.ReadInt32BigEndian(packet.AsSpan(16 + index * 4));
                return ids;
            }
        return [];
    }
}
