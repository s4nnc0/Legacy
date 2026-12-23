namespace Legacy.Server.Battle;

/// <summary>Materializes the authored five-member soldier templates for the opening encounter only.</summary>
internal static class TutorialOpeningSquads
{
    internal const int ObjectCount = 12;

    /// <summary>Group size of the soldier prototypes 181..183 (packed +8 → prototype +16 = 5 in 0002/00000004.bin).</summary>
    internal const int MembersPerGroup = 5;
    internal const byte FirstSubordinateRole = TutorialStageCodec.CaptainRole + 1;
    internal const byte LastRole = FirstSubordinateRole + ObjectCount * (MembersPerGroup - 1) - 1;
    internal const ushort KnockoutCeiling = TutorialStageCodec.PreviewKnockoutCeiling +
        ObjectCount * (MembersPerGroup - 1);

    // 0002/00000004.bin rows181..183: baseHP130, count5, type8.
    internal const ushort SubordinateHealth = 97;

    internal const ushort SubordinateLogicalHealth = 800;

    /// <summary>Event 29 combined health of one squad: the leader's own plus four native subordinates.</summary>
    internal const ushort NativeGroupHealth =
        TutorialStageCodec.InitialHealth + (MembersPerGroup - 1) * SubordinateHealth;

    internal static IEnumerable<TutorialEnemyIdentity> Expand(TutorialNpcSpawn spawn)
        => Enumerable.Range(0, MembersPerGroup)
            .Select(member => new TutorialEnemyIdentity(spawn.ObjectId, checked((byte)member)));

    internal static byte Role(byte leader, byte member)
    {
        if (member == 0) return leader;
        if (leader is < 1 or > ObjectCount || member >= MembersPerGroup)
            throw new ArgumentOutOfRangeException(nameof(member));
        return checked((byte)(FirstSubordinateRole + (leader - 1) * (MembersPerGroup - 1) + member - 1));
    }

    internal static bool IsSubordinate(byte role) =>
        MembersPerGroup > 1 && role >= FirstSubordinateRole && role <= LastRole;

    /// <summary>Wire health of a combat role.</summary>
    internal static ushort ToWire(byte role, ushort health)
    {
        if (!IsSubordinate(role)) return health;
        if (health > SubordinateLogicalHealth)
            throw new ArgumentOutOfRangeException(nameof(health));
        return checked((ushort)((health * SubordinateHealth + SubordinateLogicalHealth - 1) /
            SubordinateLogicalHealth));
    }

    /// <summary>Highest role a wave can reach, the captain included.</summary>
    internal static byte HighestRole => MembersPerGroup > 1 ? LastRole : TutorialStageCodec.CaptainRole;
}
