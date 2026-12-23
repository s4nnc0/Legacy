using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

/// <summary>NPC Life for a seat that arrives late.</summary>
public sealed partial class ArenaMatch
{
    private const int LifeEventsPerPacket = 40;

    private List<byte[]> LateNpcHealth(int participant, int sequence)
    {
        var packets = new List<byte[]>();
        var events = new ArenaBattleCodec.Events();
        for (var index = (int)NpcIds.First; index < _npcs.Capacity; index++)
        {
            var role = (ushort)index;
            var health = _npcs.HealthOf(role);
            if (health == 0 || health >= _npcs.MaximumOf(role) || !SeatShows(participant, role, out var local))
                continue;
            ArenaBattleCodec.Health(events, local, ShownLife(role, health));
            if (events.Count < LifeEventsPerPacket)
                continue;
            packets.Add(events.Build(sequence));
            events = new ArenaBattleCodec.Events();
        }
        if (events.Count > 0)
            packets.Add(events.Build(sequence));
        return packets;
    }

    /// <summary>
    /// Event 63 for every materialized group whose leader fell, before a late seat's event 29
    /// (<see cref="ArenaNpcField.LeaderDownObjects"/>).
    /// </summary>
    private List<byte[]> LeaderlessGroups(int participant, int sequence)
    {
        var packets = new List<byte[]>();
        var objects = _npcs.LeaderDownObjects();
        var events = new ArenaBattleCodec.Events();
        foreach (var objectId in objects)
        {
            ArenaBattleCodec.LeaderDown(events, objectId);
            if (events.Count < LifeEventsPerPacket)
                continue;
            packets.Add(events.Build(sequence));
            events = new ArenaBattleCodec.Events();
        }
        if (events.Count > 0)
            packets.Add(events.Build(sequence));
        if (objects.Count > 0)
            ConsoleLog.Info($"Arena match {Id}: p{participant} populates after the leaders of {objects.Count} group(s) fell: event 63 " +
                $"before their event 29 for objects [{string.Join(", ", objects.Take(16))}{(objects.Count > 16 ? ", ..." : "")}].");
        return packets;
    }
}
