using System.Buffers.Binary;
using Legacy.Server.Diagnostics;
using Legacy.Server.Game;

namespace Legacy.Server.Battle.Scenario;

/// <summary>
/// The structures of a Courtyard battle with a tower base (171 TNG: Tower Bases, CAPF 338) where the client builds them, under
/// <see cref="Configuration.ProgressionTestingRule.Retail"/>.
/// </summary>
internal static class CourtyardTowers
{
    /// <summary>The towers and urns of a tower base.</summary>
    internal const int TowersPerBase = 4, UrnsPerBase = 4;

    /// <summary>The base type whose key units are its towers.</summary>
    internal const byte TowerBaseType = 3;

    /// <summary>The CAPF entry of a quest battle.</summary>
    internal const int CapfOfTask = 0xA7;

    private sealed record Snapshot(IReadOnlyDictionary<ushort, IReadOnlyList<BattleBaseStructure>> Structures,
        IReadOnlyDictionary<ushort, string> Refusals);

    private static volatile Snapshot _snapshot = new(new Dictionary<ushort, IReadOnlyList<BattleBaseStructure>>(), new Dictionary<ushort, string>());

    internal static void Load(string clientRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientRoot);
        var path = Path.Combine(Path.GetFullPath(clientRoot), "LoadData", "4002", "0200.bin");
        Use(File.Exists(path) ? File.ReadAllBytes(path) : null);
    }

    /// <summary>The same from the bytes of 0200.bin (null: the file is missing).</summary>
    internal static void Use(byte[]? table)
    {
        var structures = new Dictionary<ushort, IReadOnlyList<BattleBaseStructure>>();
        var refusals = new Dictionary<ushort, string>();
        foreach (var battle in CourtyardQuestCapf.All)
        {
            if (!Array.Exists(battle.Targets, target => target.Type == TowerBaseType))
                continue;
            var task = battle.Row.Task;
            var reason = Allocate(battle, table, out var allocated);
            if (reason is null)
                structures[task] = allocated;
            else
                refusals[task] = reason;
            ConsoleLog.Info(reason is null
                ? $"Courtyard quest {task} (retail): CAPF {task + CapfOfTask} towers " + string.Join(", ", battle.Targets.Where(target => target.Type == TowerBaseType)
                    .Select(target => $"place {target.Place} slots {string.Join("/", allocated.Where(item => item.Base == target.Place && item.Kind == BattleBaseStructures.TowerKind).Select(item => item.Slot))}")) +
                  "; the quest is offered."
                : $"Courtyard quest {task} (retail): not offered: {reason}.");
        }
        _snapshot = new Snapshot(structures, refusals);
    }

    /// <summary>Forgets every allocation (no battle with a tower base is playable).</summary>
    internal static void Unload() =>
        _snapshot = new Snapshot(new Dictionary<ushort, IReadOnlyList<BattleBaseStructure>>(), new Dictionary<ushort, string>());

    /// <summary>Whether the battle of <paramref name="quest"/> can run: no tower base, or its towers allocated.</summary>
    internal static bool Playable(ushort quest) =>
        !CourtyardQuestCapf.All.Any(battle => battle.Row.Task == quest && Array.Exists(battle.Targets, target => target.Type == TowerBaseType)) ||
        _snapshot.Structures.ContainsKey(quest);

    /// <summary>Why the battle of <paramref name="quest"/> cannot run.</summary>
    internal static string Refusal(ushort quest) =>
        _snapshot.Refusals.TryGetValue(quest, out var reason) ? reason : "its structures were not loaded (LoadData/4002/0200.bin, LoadData/0009/00000001.bin)";

    /// <summary>
    /// The structures of the battle of <paramref name="quest"/> in the client's slots (empty when it has none or is not playable).
    /// </summary>
    internal static IReadOnlyList<BattleBaseStructure> Of(ushort quest) =>
        _snapshot.Structures.TryGetValue(quest, out var structures) ? structures : [];

    /// <summary>The bases the client builds for <paramref name="battle"/>.</summary>
    internal static string? BasesOf(CourtyardQuestCapf.Battle battle, ReadOnlySpan<byte> table, out List<CampaignMeleeBase> bases)
    {
        bases = [];
        var capf = battle.Row.Task + CapfOfTask;
        if (table.Length < 12 || !table[..4].SequenceEqual("CAPF"u8))
            return "LoadData/4002/0200.bin is missing or no CAPF archive";
        var count = BinaryPrimitives.ReadUInt32LittleEndian(table[8..]);
        if (capf >= count || 20 + (long)capf * 8 > table.Length)
            return $"0200.bin has no entry {capf}";
        var offset = BinaryPrimitives.ReadUInt32LittleEndian(table[(12 + capf * 8)..]);
        var length = BinaryPrimitives.ReadUInt32LittleEndian(table[(16 + capf * 8)..]);
        if (offset + (long)length > table.Length || length < 8)
            return $"0200.bin entry {capf} is out of bounds";
        var entry = table.Slice((int)offset, (int)length);
        var places = Math.Min(Math.Min((int)entry[4], CampaignMeleeLayouts.MaximumBases), battle.Bases.Length);
        if (places < battle.Bases.Length || 8 + places * CampaignMeleeLayouts.BaseLength > entry.Length)
            return $"0200.bin entry {capf} holds {entry[4]} bases, the battle sends {battle.Bases.Length}";
        for (var place = 0; place < places; place++)
        {
            var fields = entry.Slice(8 + place * CampaignMeleeLayouts.BaseLength, CampaignMeleeLayouts.BaseLength);
            var wire = battle.Bases[place];
            var side = wire.Owner switch { 1 => 2, 2 => 3, _ => 0 };
            bases.Add(new CampaignMeleeBase((byte)place, BinaryPrimitives.ReadInt32LittleEndian(fields), BinaryPrimitives.ReadInt32LittleEndian(fields[4..]),
                BinaryPrimitives.ReadInt32LittleEndian(fields[8..]), BinaryPrimitives.ReadInt32LittleEndian(fields[12..]), side, 0, 0, 0) { AssignedType = wire.Type });
        }
        return null;
    }

    private static string? Allocate(CourtyardQuestCapf.Battle battle, byte[]? table, out IReadOnlyList<BattleBaseStructure> allocated)
    {
        allocated = [];
        if (table is null)
            return "LoadData/4002/0200.bin is missing";
        if (BasesOf(battle, table, out var bases) is { } reason)
            return reason;
        var structures = BattleBaseStructures.Allocate(BattleSceneObjects.Of(battle.Row.Map, 0), bases, battle.Row.Map);
        foreach (var target in battle.Targets.Where(target => target.Type == TowerBaseType))
        {
            var towers = structures.Count(item => item.Base == target.Place && item.Kind == BattleBaseStructures.TowerKind);
            var urns = structures.Count(item => item.Base == target.Place && item.Kind == BattleBaseStructures.UrnKind);
            if (towers != TowersPerBase || urns != UrnsPerBase)
                return $"tower base {target.Place} of CAPF {battle.Row.Task + CapfOfTask} has {towers} towers and {urns} urns, not {TowersPerBase} and " +
                    $"{UrnsPerBase} (LoadData/0009/00000001.bin)";
        }
        allocated = structures;
        return null;
    }
}
