using System.Collections.Concurrent;
using Legacy.Server.Battle;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Game;

/// <summary>Select one authored layout per launch, independently of the room's objective and environment.</summary>
public static class BattleLayoutRandomizer
{
    private static volatile RandomBattleLayoutsTestingRule _rule = RandomBattleLayoutsTestingRule.Off;

    /// <summary>The variants of every (room mode, map) of one layouts object, with the default scene tables.</summary>
    private sealed class Census(CampaignMeleeLayouts layouts)
    {
        public readonly CampaignMeleeLayouts Layouts = layouts;
        public readonly ConcurrentDictionary<(byte Mode, byte Map), (byte[] Variants, string[] Excluded)> Entries = new();
    }

    private static volatile Census? _census;
    private static int _refusals;

    /// <summary>The rule of every launch afterwards (testing.randomBattleLayouts, set once at start in both roles).</summary>
    public static RandomBattleLayoutsTestingRule Rule => _rule;

    public static bool Enabled => _rule == RandomBattleLayoutsTestingRule.On;

    /// <summary>Sets the rule; a value outside the enum is refused and the rule stays.</summary>
    public static void Use(RandomBattleLayoutsTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.randomBattleLayouts must be off or on; the configuration gives {rule:D}.");
        _rule = rule;
    }

    /// <summary>The start line of testing.randomBattleLayouts.</summary>
    public static string StartLine(RandomBattleLayoutsTestingRule rule) => rule == RandomBattleLayoutsTestingRule.On
        ? "Battle layouts: random authored field variants (once per match; original layout fallback)."
        : $"Battle layouts: {rule} (every battle takes its map's fixed variant).";

    // Preserve the old variant-5 feature gates when disabled.
    public static bool UsesFieldFeatures(ArenaRules rules) =>
        rules.Variant == PvpKind.Variant || (Enabled && rules.Variant < CampaignMeleeLayouts.VariantCount &&
            (rules.Mode is 0 or 1 or ArenaBattleCodec.ArenaMode) && ArenaProtocol.AllMapsField(rules.Map));

    internal static byte Select(CampaignMeleeLayouts layouts, PvpKind kind, byte map, int roomId,
        bool arenaField, Func<byte, byte, IReadOnlyList<BattleSceneObject>>? sceneLookup = null,
        Func<int, int>? roll = null)
    {
        if (!Enabled) return PvpKind.Variant;
        if (!ArenaProtocol.AllMapsField(map) || (kind.IsArena && !arenaField) ||
            (kind == PvpKind.Melee && (map is 3 or 13 or 20)))
        {
            ConsoleLog.Info($"Battle layout: room 0x{roomId:X8}, map {map} {MeleeMaps.NameOf(map)}: " +
                $"variant {PvpKind.Variant} (special/non-field map).");
            return PvpKind.Variant;
        }
        if (Variants(layouts, kind, map, sceneLookup) is not { } found)
        {
            ConsoleLog.Info($"Battle layout: room 0x{roomId:X8}, map {map}: variant {PvpKind.Variant} " +
                "(baseline base, troop or scene table unavailable).");
            return PvpKind.Variant;
        }
        var (eligible, rejected) = found;
        var chosen = eligible[roll is not null ? roll(eligible.Length) :
            BattleAiSeeds.On ? SeededDraw(roomId, eligible.Length) : Random.Shared.Next(eligible.Length)];
        ConsoleLog.Info($"Battle layout: room 0x{roomId:X8}, map {map} {MeleeMaps.NameOf(map)}, " +
            $"variant {chosen}, entry {map * CampaignMeleeLayouts.VariantCount + chosen}; " +
            $"eligible [{string.Join(", ", eligible)}]" +
            (rejected.Length == 0 ? "." : $"; excluded [{string.Join("; ", rejected)}]."));
        return chosen;
    }

    /// <summary>The draw of one of <paramref name="count"/> under testing.aiSeed seeded.</summary>
    internal static int SeededDraw(int roomId, int count) => (int)(((ulong)((uint)roomId * 2654435761u) * (uint)count) >> 32);

    internal static (byte[] Variants, string[] Excluded)? Variants(CampaignMeleeLayouts layouts, PvpKind kind, byte map,
        Func<byte, byte, IReadOnlyList<BattleSceneObject>>? sceneLookup = null)
    {
        var lookup = sceneLookup ?? BattleSceneObjects.Of;
        if (!layouts.TryGetBases(map, PvpKind.Variant, out var originalBases) || originalBases.Count == 0 ||
            !layouts.TryGetObjects(map, PvpKind.Variant, out var originalRows) || originalRows.Count == 0 ||
            lookup(map, PvpKind.Variant).Count == 0)
            return null;
        if (sceneLookup is not null)
            return Eligible(layouts, kind, map, originalBases, originalRows, sceneLookup);
        var census = _census;
        if (census is null || !ReferenceEquals(census.Layouts, layouts))
            _census = census = new Census(layouts);
        return census.Entries.GetOrAdd((kind.RoomMode, map), _ => Eligible(layouts, kind, map, originalBases, originalRows, lookup));
    }

    private static (byte[] Variants, string[] Excluded) Eligible(CampaignMeleeLayouts layouts, PvpKind kind, byte map,
        IReadOnlyList<CampaignMeleeBase> originalBases, IReadOnlyList<CampaignMeleeObject> originalRows,
        Func<byte, byte, IReadOnlyList<BattleSceneObject>> sceneLookup)
    {
        var eligible = new List<byte>();
        var rejected = new List<string>();
        var originalGroups = CampaignNpcPlanner.FieldGroups(layouts, map, PvpKind.Variant);
        for (byte variant = 0; variant < CampaignMeleeLayouts.VariantCount; variant++)
        {
            // Always retain the old layout as the safe fallback; the existing launch checks it.
            if (variant == PvpKind.Variant) { eligible.Add(variant); continue; }
            Interlocked.Increment(ref _refusals);
            var reason = Refusal(layouts, kind, map, variant, originalBases, originalRows, originalGroups, sceneLookup(map, variant));
            if (reason is null) eligible.Add(variant); else rejected.Add($"{variant}: {reason}");
        }
        return ([.. eligible], [.. rejected]);
    }

    private static string? Refusal(CampaignMeleeLayouts layouts, PvpKind kind, byte map, byte variant,
        IReadOnlyList<CampaignMeleeBase> originalBases, IReadOnlyList<CampaignMeleeObject> originalRows,
        IReadOnlyList<CampaignNpcSource> originalGroups, IReadOnlyList<BattleSceneObject> scene)
    {
        if (!layouts.TryGetObjects(map, variant, out var rows) || rows.Count == 0)
            return "troop table missing";
        if (rows.Any(row => row.ObjectId > S2CLayout.LastObject || row.Prototype > S2CLayout.LastPrototype) ||
            rows.Select(row => row.ObjectId).Distinct().Count() != rows.Count)
            return "invalid or duplicate object ID";
        for (var seat = 0; seat < ArenaBattleCodec.RoleCount; seat++)
        {
            var team = seat % 2;
            var prototype = (team == 0 ? CampaignMeleeLayouts.FirstParticipantPrototype :
                CampaignMeleeLayouts.FirstEnemyParticipantPrototype) + seat / 2;
            var spawns = rows.Where(row => row.Team == team && row.Prototype == prototype).ToArray();
            if (spawns.Length != 1 || spawns[0].Placeholder || spawns[0].Heading > 7 ||
                spawns[0].X >= 800 || spawns[0].Z >= 800 ||
                CampaignNpcSource.TeamOfObject(spawns[0].ObjectId) != team)
                return $"invalid player seat {seat}";

            if (kind == PvpKind.Melee)
            {
                var companion = ArenaMatch.CompanionPrototypeOf(seat);
                if (ValidCompanion(originalRows, companion) && !ValidCompanion(rows, companion))
                    return $"missing lieutenant seat {seat}";
            }
        }
        if (!layouts.TryGetBases(map, variant, out var bases) || bases.Count == 0)
            return "base table missing";
        if (bases.Any(item => item.CellX is < 0 or > 15 || item.CellZ is < 0 or > 15 ||
            item.Side is < 0 or > 5 || item.Rotation is < 0 or > 3) || bases.Select(item => (item.CellX, item.CellZ)).Distinct().Count() != bases.Count)
            return "invalid or overlapping bases";
        for (byte owner = 1; owner <= 2; owner++)
        {
            if (bases.Count(item => item.IsSupply && item.Owner == owner) !=
                originalBases.Count(item => item.IsSupply && item.Owner == owner))
                return $"supply base mismatch for team {owner - 1}";
            if (originalBases.Any(item => !item.IsFake && !item.IsSupply && item.Owner == owner) &&
                !bases.Any(item => !item.IsFake && !item.IsSupply && item.Owner == owner))
                return $"no capturable base for team {owner - 1}";
        }
        // Reserve enough IDs for every garrison even if ordinary base types are randomized to nine groups.
        for (byte owner = 1; owner <= 3; owner++)
        {
            var occupied = rows.Count(row => CampaignNpcSource.TeamOfObject(row.ObjectId) == owner - 1);
            var needed = bases.Where(item => item.Owner == owner).Sum(item =>
                item.IsFake || item.IsSupply ? CampaignGarrisons.UnitCount(item.Type) : 9);
            if (occupied + needed > 256) return $"insufficient garrison slots for owner {owner}";
        }
        var groups = CampaignNpcPlanner.FieldGroups(layouts, map, variant);
        if (groups.Count == 0 || groups.Any(group => group.Heading > 7 || group.X is < 0 or >= 800 || group.Z is < 0 or >= 800 ||
            group.Team != CampaignNpcSource.TeamOfObject(group.ObjectId)))
            return "invalid field groups";
        for (byte team = 0; team < 3; team++)
        {
            if (originalGroups.Any(group => group.Team == team && group.Role == CampaignUnitRole.Soldier) &&
                !groups.Any(group => group.Team == team && group.Role == CampaignUnitRole.Soldier))
                return $"missing soldiers for team {team}";
            if (originalGroups.Any(group => group.Team == team && group.Role == CampaignUnitRole.Field) &&
                !groups.Any(group => group.Team == team && group.Role == CampaignUnitRole.Field))
                return $"missing field officers for team {team}";
        }
        if (scene.Count == 0) return "scene table missing";
        // Allow for the largest structure template each ordinary base can draw and 12 extra map objects.
        var structures = bases.Sum(item => item.IsSupply || item.IsFake
            ? BattleBaseStructures.Allocate([], [item], map).Count
            : new byte[] { 1, 2, 3, 4, 6 }.Max(type =>
                BattleBaseStructures.Allocate([], [item with { AssignedType = type }], map).Count));
        if (scene.Count + structures + 12 > BattleSceneObjects.MaximumObjects)
            return "insufficient scene slots for base structures";
        return null;
    }

    private static bool ValidCompanion(IReadOnlyList<CampaignMeleeObject> rows, ushort prototype)
    {
        var matches = rows.Where(row => row.Prototype == prototype).ToArray();
        return matches.Length == 1 && matches[0] is
            { ObjectId: <= S2CLayout.LastObject, Heading: <= 7, X: <= 790, Z: <= 790 };
    }
}
