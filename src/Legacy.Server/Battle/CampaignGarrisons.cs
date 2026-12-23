using Legacy.Server.Game;

namespace Legacy.Server.Battle;

/// <summary>What a unit is to the capture rules of its base (table 2, 39..42 and 49..53).</summary>
public enum CampaignUnitRole : byte
{
    Field,
    Commander,
    Captain,
    Soldier,
    TowerGuard,
    Officer,
    SupplyOfficer,
    Juggernaut,
}

/// <summary>One NPC group the server can materialize with event 29.</summary>
public sealed record CampaignNpcSource(ushort ObjectId, ushort Prototype, int X, int Z, byte Heading, byte Team,
    byte GroupSize, ushort LeaderHealth, ushort SubordinateHealth, int Base, int Unit, CampaignUnitRole Role)
{
    /// <summary>
    /// testing.spirits campaign: the general g (string table 27) this group is; 0 for every other group (SpiritCampaign.cs).
    /// </summary>
    public byte General { get; init; }

    public static byte TeamOfObject(ushort objectId) => objectId < 256 ? (byte)0 : objectId < 512 ? (byte)1 : (byte)2;
}

/// <summary>The garrisons the client builds for the bases at battle start.</summary>
public static class CampaignGarrisons
{
    public const ushort CommanderPrototype = 166;

    private static readonly byte[] UnitCounts = [5, 9, 9, 9, 9, 7, 5];
    private static readonly ushort[] RangeTops = [767, 255, 511, 767];

    private static readonly short[] MemberPrototypes =
    [
        172, 173, 173, 172, -1, -1, -1, -1,
        168, 168, 168, 168, 172, 181, 172, 181, // 1 captain base
        181, 182, 183, 181, 182, 183, 181, 182,
        191, 191, 191, 191, 172, 173, 173, 172,
        26, 184, 185, 172, 181, 173, 184, 185, // 4 officer base
        28, 29, 166, 166, 166, 166, -1, -1,
        228, 228, 228, 228, -1, -1, -1, -1, // 6 juggernaut base
    ];

    private static readonly (byte X, byte Z)[] MemberOffsets =
    [
        (1, 1), (3, 1), (1, 3), (3, 3), (0, 0), (0, 0), (0, 0), (0, 0),
        (0, 0), (4, 0), (0, 4), (4, 4), (2, 1), (1, 2), (3, 2), (2, 3),
        (0, 0), (4, 0), (1, 1), (3, 1), (1, 3), (3, 3), (0, 4), (4, 4),
        (0, 0), (4, 0), (0, 4), (4, 4), (1, 1), (3, 1), (1, 3), (3, 3),
        (1, 2), (0, 0), (4, 0), (2, 1), (3, 2), (1, 3), (0, 4), (4, 4),
        (1, 2), (3, 2), (1, 1), (3, 1), (1, 3), (3, 3), (0, 0), (0, 0),
        (1, 0), (4, 1), (0, 3), (3, 4), (0, 0), (0, 0), (0, 0), (0, 0),
    ];

    public static int UnitCount(byte type) => type < UnitCounts.Length ? UnitCounts[type] : 0;

    public static ushort MemberPrototype(byte type, int member, byte owner)
    {
        var prototype = MemberPrototypes[type * 8 + member];
        return prototype switch
        {
            26 when owner == 2 => 38,
            26 when owner == 3 => 50,
            28 when owner == 2 => 40,
            29 when owner == 2 => 41,
            _ => (ushort)prototype,
        };
    }

    public static CampaignUnitRole RoleOf(byte type, int member) => (type, member) switch
    {
        (1, < 4) => CampaignUnitRole.Captain,
        (3, < 4) => CampaignUnitRole.TowerGuard,
        (4, 0) => CampaignUnitRole.Officer,
        (5, < 2) => CampaignUnitRole.SupplyOfficer,
        (5, _) => CampaignUnitRole.Soldier,
        (6, < 4) => CampaignUnitRole.Juggernaut,
        _ => CampaignUnitRole.Soldier,
    };

    /// <summary>The garrison objects of every base, allocated exactly as the client allocates them.</summary>
    public static IReadOnlyList<CampaignNpcSource> Build(CampaignMeleeLayouts layouts, IReadOnlyList<CampaignMeleeBase> bases,
        IEnumerable<ushort> authoredObjects)
    {
        ArgumentNullException.ThrowIfNull(layouts);
        var used = new HashSet<ushort>(authoredObjects);
        var sources = new List<CampaignNpcSource>();
        foreach (var item in bases)
        {
            var owner = item.Owner;
            if (owner > 3)
                continue;
            for (var unit = 0; unit < UnitCount(item.Type); unit++)
            {
                if (!TryAllocate(used, RangeTops[owner], out var objectId))
                    break;
                ushort prototype;
                int x, z;
                CampaignUnitRole role;
                if (unit == 0)
                {
                    prototype = CommanderPrototype;
                    x = item.CentreX;
                    z = item.CentreZ;
                    role = CampaignUnitRole.Commander;
                }
                else
                {
                    var member = unit - 1;
                    prototype = MemberPrototype(item.Type, member, owner);
                    var offset = MemberOffsets[item.Type * 8 + member];
                    x = (item.CellX * 5 + offset.X) * 10 + 5;
                    z = (item.CellZ * 5 + offset.Z) * 10 + 5;
                    role = RoleOf(item.Type, member);
                }
                if (!layouts.TryGetPrototype(prototype, out var definition))
                    continue;
                var (leader, subordinate) = CampaignNpcPlanner.HealthOf(definition);
                sources.Add(new CampaignNpcSource(objectId, prototype, x, z, 4, CampaignNpcSource.TeamOfObject(objectId),
                    definition.GroupSize, leader, subordinate, item.Index, unit, role));
            }
        }
        return sources;
    }

    /// <summary>The garrison the client builds for a base's new owner at a capture.</summary>
    public static IReadOnlyList<CampaignNpcSource> Rebuild(CampaignMeleeLayouts layouts, CampaignMeleeBase item, byte owner,
        HashSet<ushort> used, IReadOnlyCollection<CampaignNpcSource> known)
    {
        ArgumentNullException.ThrowIfNull(layouts);
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(used);
        ArgumentNullException.ThrowIfNull(known);
        if (owner is 0 or > 3)
            return [];
        var top = RangeTops[owner];
        var start = -1;
        for (var candidate = (int)top; candidate > top - 90; candidate--)
            if (known.Any(source => source.ObjectId == candidate && source.Base == item.Index))
            {
                start = candidate;
                break;
            }
        var sources = new List<CampaignNpcSource>();
        for (var unit = 0; unit < UnitCount(item.Type); unit++)
        {
            ushort objectId;
            if (start >= 0)
            {
                if (start - unit < 0)
                    break;
                objectId = (ushort)(start - unit);
                used.Add(objectId);
            }
            else if (!TryAllocate(used, top, out objectId))
                break;
            ushort prototype;
            int x, z;
            CampaignUnitRole role;
            if (unit == 0)
            {
                prototype = CommanderPrototype;
                x = item.CentreX;
                z = item.CentreZ;
                role = CampaignUnitRole.Commander;
            }
            else
            {
                var member = unit - 1;
                prototype = MemberPrototype(item.Type, member, owner);
                var offset = MemberOffsets[item.Type * 8 + member];
                x = (item.CellX * 5 + offset.X) * 10 + 5;
                z = (item.CellZ * 5 + offset.Z) * 10 + 5;
                role = RoleOf(item.Type, member);
            }
            if (!layouts.TryGetPrototype(prototype, out var definition))
                continue;
            var (leader, subordinate) = CampaignNpcPlanner.HealthOf(definition);
            sources.Add(new CampaignNpcSource(objectId, prototype, x, z, 4, CampaignNpcSource.TeamOfObject(objectId),
                definition.GroupSize, leader, subordinate, item.Index, unit, role));
        }
        return sources;
    }

    private static bool TryAllocate(HashSet<ushort> used, ushort top, out ushort objectId)
    {
        for (var candidate = (int)top; candidate >= 0; candidate--)
        {
            if (used.Add((ushort)candidate))
            {
                objectId = (ushort)candidate;
                return true;
            }
        }
        objectId = 0;
        return false;
    }
}
