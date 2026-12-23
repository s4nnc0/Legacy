namespace Legacy.Server.Battle;

public static partial class ArenaBattleCodec
{
    /// <summary>Command 8 of event 22: the state of a fire group of the map.</summary>
    public const ushort MapFireCommand = 8;

    /// <summary>The fire groups a scene object names, 0..9: the areas of LoadData/0009/p50000000.bin.</summary>
    public const int MapFireGroups = 10;

    /// <summary>Event 22 with command 8, the group and state 0.</summary>
    public static Events ExtinguishMapFire(Events events, int group)
    {
        ArgumentNullException.ThrowIfNull(events);
        return group is >= 0 and < MapFireGroups
            ? events.Add((22, 7), (MapFireCommand, 16), ((uint)group, 16), (0, 16), (0, 16), (0, 16), (0, 16), (0, 16), (0, 16), (0, 16))
            : throw new ArgumentOutOfRangeException(nameof(group), $"event 22 command 8 takes fire group 0..{MapFireGroups - 1} (group {group})");
    }
}
