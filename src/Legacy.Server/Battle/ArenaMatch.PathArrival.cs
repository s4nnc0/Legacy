using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    /// <summary>The Wait lieutenant stops within 300 world of its master.</summary>
    public const int WaitLeadWorld = 300;

    /// <summary>The lieutenant command Wait.</summary>
    public const byte WaitCommand = 2;

    /// <summary>C2S 25 / S2C 55 coordinates are world / 8.</summary>
    public const int PathUnitWorld = 8;

    public const int PathLeadMinimum = 1, PathLeadMaximum = 9999;

    /// <summary>SyncReport, before the recipients of an owner's C2S 25.</summary>
    private (uint X, uint Z)? PathLead(ushort role, bool own, ReadOnlySpan<byte> payload, int bodyOffset)
    {
        if (own || _lagOptions.PathArrival != PathArrivalMode.Proven || !IsWaitLieutenant(role))
            return null;
        return LeadGoal((int)ArenaBattleCodec.ReadBits(payload, bodyOffset + 7, 14), (int)ArenaBattleCodec.ReadBits(payload, bodyOffset + 21, 14),
            (int)ArenaBattleCodec.ReadBits(payload, bodyOffset + 35, 14), (int)ArenaBattleCodec.ReadBits(payload, bodyOffset + 49, 14), WaitLeadWorld);
    }

    /// <summary>A present lieutenant row whose master drives it and whose mirrored command is Wait.</summary>
    private bool IsWaitLieutenant(ushort role)
    {
        if (!IsLieutenantSlot(role)) return false;
        var master = MasterOfId(role);
        return _ltPresent[master] && _npcOwner[role] == master && _ltCommand[master] == WaitCommand;
    }

    /// <summary>
    /// Goal + û · lead / 8, û the unit vector from the place to the goal, rounded and clamped to 1..9999; null for a goal (0, 0) or a goal
    /// under one unit from the place.
    /// </summary>
    internal static (uint X, uint Z)? LeadGoal(int x, int z, int goalX, int goalZ, int leadWorld)
    {
        if (goalX == 0 && goalZ == 0) return null;
        double dx = goalX - x, dz = goalZ - z;
        var length = Math.Sqrt(dx * dx + dz * dz);
        if (length < 1) return null;
        var step = (double)leadWorld / PathUnitWorld / length;
        return ((uint)Math.Clamp(Math.Round(goalX + dx * step, MidpointRounding.AwayFromZero), PathLeadMinimum, PathLeadMaximum),
            (uint)Math.Clamp(Math.Round(goalZ + dz * step, MidpointRounding.AwayFromZero), PathLeadMinimum, PathLeadMaximum));
    }

    /// <summary>One recipient's S2C 55.</summary>
    private static void RelayPathFor(ArenaBattleCodec.Events events, byte role, ReadOnlySpan<byte> payload, int bodyOffset, (uint X, uint Z)? lead)
    {
        if (lead is { } goal)
            RelayPathLead(events, role, payload, bodyOffset, goal.X, goal.Z);
        else
            ArenaBattleCodec.RelayPath(events, role, payload, bodyOffset);
    }

    /// <summary>S2C 55: role 7, the reported place (14, 14), the led goal (14, 14), 2 bits.</summary>
    internal static ArenaBattleCodec.Events RelayPathLead(ArenaBattleCodec.Events events, byte role, ReadOnlySpan<byte> payload, int bodyOffset,
        uint goalX, uint goalZ) =>
        events.Add((55, 7), (role, 7), (ArenaBattleCodec.ReadBits(payload, bodyOffset + 7, 14), 14),
            (ArenaBattleCodec.ReadBits(payload, bodyOffset + 21, 14), 14), (goalX, 14), (goalZ, 14), (0, 2));
}
