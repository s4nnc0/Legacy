using System.Buffers.Binary;
using Legacy.Server.Battle.Split;
using Legacy.Server.Configuration;
using Legacy.Server.Game;

namespace Legacy.Server.Battle;

/// <summary>
/// testing.spirits campaign: the general of each side's front stands in a Campaign battle, and the Spirit of the enemy general goes to
/// every winner once he fell.
/// </summary>
internal static class SpiritCampaign
{
    /// <summary>The rows of the generals: team 0 and team 1, with their prototypes.</summary>
    public const ushort OwnObject = 2, EnemyObject = 258, OwnPrototype = 2, EnemyPrototype = 3;

    /// <summary>The leader selector of unit 0 (0x34) less the first general's number (2).</summary>
    public const int SelectorBase = 50;

    public const int FirstGeneral = 2, LastGeneral = 51;

    /// <summary>The general's Life, the most event 29 takes for a leader (0x640).</summary>
    public const ushort LeaderLife = 1600;

    /// <summary>The most Life event 29 takes for a whole group (0x15E0).</summary>
    public const ushort CombinedLife = 5600;

    /// <summary>The most Spirits of one general a character is given, below the item stack of testing.itemStacks.</summary>
    public const int StackMaximum = 9;

    public static bool On => ArenaMatch.SpiritsRule.HasFlag(SpiritsTestingRule.Campaign);

    public static bool IsGeneral(int general) => general is >= FirstGeneral and <= LastGeneral;

    /// <summary>The Spirit of a general; 0 for a number without one.</summary>
    public static ushort ItemOf(int general) => !IsGeneral(general) ? (ushort)0 : (ushort)(general <= 49 ? 75 + general : 424 + general);

    /// <summary>Whether the item is a Spirit with a name: 77..124, 474 and 475.</summary>
    public static bool IsSpirit(int item) => item is >= 77 and <= 124 or 474 or 475;

    /// <summary>The most of a Spirit the end of a battle may leave held.</summary>
    public static int StackMaximumOf(ushort item) => Math.Min(StackMaximum, ItemStacks.MaximumOf(item));

    /// <summary>The item types a character may hold (the capacity of the shelves and of every purchase).</summary>
    public static int ItemTypes => ProgressionRules.Retail ? Game.Scenario.RetailHouse.ItemTypes : CityMarketCatalog.ItemTypeCapacity;

    /// <summary>The Life of one subordinate of a general whose group has <paramref name="size"/> members.</summary>
    public static ushort SubordinateLife(int size) =>
        size <= 1 ? (ushort)1 : (ushort)Math.Min(3 * LeaderLife / 4, (CombinedLife - LeaderLife) / (size - 1));

    /// <summary>
    /// The council's general of a front for <paramref name="team"/> (0 the player's side, 1 the enemy); 0 when the Campaign, the front or a
    /// general with a Spirit is missing.
    /// </summary>
    public static int GeneralOf(uint campaign, int front, int side, int team)
    {
        if (!CampaignEntry.World.TryFind(campaign, out var found) || found.Council is not { } council || side is not (0 or 1) ||
            front < 0 || front >= council.Fronts.Count)
            return 0;
        var generals = (side == 0) == (team == 0) ? council.Fronts[front].FirstGenerals : council.Fronts[front].SecondGenerals;
        return generals.Count > 0 && IsGeneral(generals[0]) ? generals[0] : 0;
    }

    /// <summary>The plan with the generals of its front, after the field groups and the garrisons.</summary>
    public static CampaignBattlePlan WithGenerals(CampaignBattlePlan plan, CampaignMeleeLayouts layouts)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(layouts);
        if (!On || plan.Campaign == 0 || !layouts.TryGetObjects(plan.Map, plan.Variant, out var objects))
            return plan;
        var generals = new List<CampaignNpcSource>(2);
        for (var team = 0; team < 2; team++)
        {
            var general = GeneralOf(plan.Campaign, plan.Front, plan.Side, team);
            var (objectId, prototypeId) = team == 0 ? (OwnObject, OwnPrototype) : (EnemyObject, EnemyPrototype);
            if (general == 0 || objects.FirstOrDefault(item => item.ObjectId == objectId) is not { Placeholder: true } row ||
                row.Prototype != prototypeId || !layouts.TryGetPrototype(prototypeId, out var prototype) || prototype.GroupSize is < 1 or > 9)
                continue;
            generals.Add(new CampaignNpcSource(row.ObjectId, row.Prototype, row.X, row.Z, row.Heading, row.Team, prototype.GroupSize,
                LeaderLife, SubordinateLife(prototype.GroupSize), -1, -1, CampaignUnitRole.Officer) { General = (byte)general });
        }
        return generals.Count == 0 ? plan : plan with { Sources = [.. plan.Sources, .. generals] };
    }

    /// <summary>The world records of prototypes 2.. of the generals that stand: word 0 the base Life, word 2 the leader selector.</summary>
    public static void WriteWorld(Span<byte> records, CampaignBattlePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.Campaign == 0)
            return;
        foreach (var source in plan.Sources)
        {
            if (source.General == 0)
                continue;
            var record = records.Slice((source.Prototype - 2) * 14, 14);
            BinaryPrimitives.WriteUInt16BigEndian(record, source.LeaderHealth);
            BinaryPrimitives.WriteUInt16BigEndian(record[2..], (ushort)(SelectorBase + source.General));
        }
    }

    /// <summary>
    /// The opening population with one event 15 in front of it for each general of the plan; the population itself without one.
    /// </summary>
    public static IReadOnlyList<byte[]> WithRearms(int sequence, CampaignBattlePlan plan, IReadOnlyList<byte[]> population)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(population);
        var rearms = plan.Sources.Where(source => source.General != 0)
            .Select(source => ArenaBattleCodec.Rearm(new ArenaBattleCodec.Events(), source.ObjectId).Build(sequence)).ToList();
        return rearms.Count == 0 ? population : [.. rearms, .. population];
    }

    /// <summary>Event 20 for a fallen general whose last members leave the field, after their events 33.</summary>
    public static byte[] Down(int sequence, ushort objectId) =>
        ArenaBattleCodec.GroupDefeated(new ArenaBattleCodec.Events(), objectId).Build(sequence);

    /// <summary>The enemy general of the plan; 0 when none stands.</summary>
    public static int EnemyGeneralIn(CampaignBattlePlan plan) =>
        plan.Sources.FirstOrDefault(source => source.General != 0 && source.Team == 1)?.General ?? 0;

    /// <summary>
    /// The Spirit a winner gets: only with a victory, by the bases or by the judgment, and once the enemy general fell; else 0.
    /// </summary>
    public static ushort SpiritOf(CampaignBattleOutcome outcome, int fallenGeneral) =>
        outcome is CampaignBattleOutcome.Victory or CampaignBattleOutcome.JudgedVictory ? ItemOf(fallenGeneral) : (ushort)0;

    /// <summary>The town's own answer to what a battle of the Battle process may give.</summary>
    public static ushort TownSpiritOf(SoloFinishedMessage message, int launchedCharacter, CampaignBattlePlan? launched)
    {
        if (!On || message is not { Result: { } result, Entry: { Victory: true } entry, Front: { } front })
            return 0;
        if (launched is not null && (launchedCharacter != entry.CharacterId || launched.Campaign != front.Campaign ||
                launched.Front != front.Front || launched.Side != front.Side))
            return 0;
        return SpiritOf((CampaignBattleOutcome)result.Outcome,
            launched is not null ? EnemyGeneralIn(launched) : GeneralOf(front.Campaign, front.Front, front.Side, team: 1));
    }

    /// <summary>
    /// Whether a reward over the link is exactly one named Spirit, the one the town computed (0: none), and nothing else.
    /// </summary>
    public static bool Accepts(LinkRewards? rewards, ushort expected) =>
        expected != 0 && rewards is { Gold: 0, LegacyPoints: 0, Exp: 0, Items: [{ Count: 1 } item] } && item.ItemId == expected;

    /// <summary>The line of a room whose battle has generals.</summary>
    public static string RoomLine(CampaignBattlePlan plan) =>
        $"Campaign {plan.Campaign} front {plan.Front} side {plan.Side}: generals [" + string.Join(", ", plan.Sources
            .Where(source => source.General != 0)
            .Select(source => $"{(source.Team == 0 ? "own" : "enemy")} {source.General} as object {source.ObjectId} at {source.X}/{source.Z}, " +
                $"Life {source.LeaderHealth} + {source.GroupSize - 1} x {source.SubordinateHealth}")) +
        $"]; Spirit of the enemy general: item {ItemOf(EnemyGeneralIn(plan))}.";

    /// <summary>The line of a battle's end with an enemy general on the field.</summary>
    public static string EndLine(long connectionId, int characterId, CampaignBattleResult result, int general, bool fell, bool taken) =>
        $"Battle[{connectionId}] Campaign Spirit: the enemy general {general} {(fell ? "fell" : "did not fall")}, {result.Outcome}: " +
        (result.Spirit == 0 ? "no Spirit."
            : $"item {result.Spirit} for character {characterId} " + (taken ? "went with the battle's record." : "was not taken with the battle's record."));
}
