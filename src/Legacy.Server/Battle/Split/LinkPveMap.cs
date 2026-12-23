using System.Net;
using Legacy.Server.Domain;
using Legacy.Server.Game;
using Legacy.Server.Persistence;

namespace Legacy.Server.Battle.Split;

/// <summary>The solo messages and the battle's own records, both ways.</summary>
public static class LinkPveMap
{
    /// <summary>The descriptor of a plan: everything but the participants, the bases and the NPC groups.</summary>
    public static LinkCampaignPlan ToLink(CampaignBattlePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return new LinkCampaignPlan(plan.Campaign, plan.Battlefield, plan.Front, plan.Side, plan.OwnForce, plan.EnemyForce, plan.Map,
            plan.Variant, plan.TimeLimitSeconds, plan.ReturnScene, LinkMatchMap.ToLink(plan.ReturnSpawn));
    }

    /// <summary>
    /// The plan as the room builds it (<c>CampaignRoomProtocol.TryCreate</c>): participant p is the authored object of team p % 2, slot p /
    /// 2.
    /// </summary>
    public static CampaignBattlePlan ToPlan(LinkCampaignPlan link, CampaignMeleeLayouts layouts)
    {
        ArgumentNullException.ThrowIfNull(link);
        ArgumentNullException.ThrowIfNull(layouts);
        var participants = new List<CampaignMeleeObject>(CampaignBattlePlan.ParticipantCount);
        for (var index = 0; index < CampaignBattlePlan.ParticipantCount; index++)
            if (layouts.TryGetParticipant(link.Map, link.Variant, CampaignBattlePlan.TeamOf(index), index / 2, out var participant))
                participants.Add(participant);
        if (participants.Count != CampaignBattlePlan.ParticipantCount)
            throw new InvalidDataException($"The melee layouts give {participants.Count} of the {CampaignBattlePlan.ParticipantCount} " +
                $"participants of map {link.Map}, variant {link.Variant}.");
        if (!layouts.TryGetBases(link.Map, link.Variant, out var bases))
            bases = [];
        var plan = new CampaignBattlePlan(link.Campaign, link.Battlefield, link.Front, link.Side, link.OwnForce, link.EnemyForce, link.Map,
            link.Variant, participants, link.TimeLimitSeconds)
        {
            Bases = bases,
            Sources = CampaignNpcPlanner.Plan(layouts, link.Map, link.Variant, bases),
            ReturnScene = link.ReturnScene,
            ReturnSpawn = LinkMatchMap.ToSpawn(link.ReturnSpawn),
        };
        // testing.spirits campaign: the generals of the front, as the town's room places them (Battle/SpiritCampaign.cs).
        return SpiritCampaign.On ? SpiritCampaign.WithGenerals(plan, layouts) : plan;
    }

    /// <summary>The copy the character wears (null when it names none or its list lacks it).</summary>
    public static WeaponInstance? EquippedCopy(Character character)
    {
        ArgumentNullException.ThrowIfNull(character);
        return character.EquippedWeaponInstanceId == 0
            ? null
            : character.Weapons.FirstOrDefault(copy => copy.Id == character.EquippedWeaponInstanceId);
    }

    /// <summary>The character as a Campaign battle reads it: the bootstrap record and the one copy it wears.</summary>
    public static Character ToCharacter(LinkCharacter link, WeaponInstance? equipped)
    {
        var character = LinkMatchMap.ToCharacter(link);
        return equipped is null ? character : character with { Weapons = [equipped] };
    }

    /// <summary>The town's lease of the player (its own admission, token, address and the tick it ends).</summary>
    public static LinkLease ToLease(BattleAdmission admission, ReadOnlySpan<byte> token, IPAddress address, long expiresAtTick) =>
        LinkMatchMap.ToLink(admission, token, address, expiresAtTick);

    public static LinkCampaignResult ToLink(CampaignBattleResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return new LinkCampaignResult(result.AccountId, result.CharacterId, result.Campaign, (byte)result.Outcome, result.KnockoutCount,
            result.Elapsed.Ticks, result.ReturnScene, LinkMatchMap.ToLink(result.ReturnSpawn), result.BasesCaptured,
            result.OfficersDefeated, result.FlaskUpgrades);
    }

    public static CampaignBattleResult ToResult(LinkCampaignResult link)
    {
        ArgumentNullException.ThrowIfNull(link);
        return new CampaignBattleResult(link.AccountId, link.CharacterId, link.Campaign, (CampaignBattleOutcome)link.Outcome, link.Knockouts,
            TimeSpan.FromTicks(link.ElapsedTicks), link.ReturnScene, LinkMatchMap.ToSpawn(link.ReturnSpawn))
        {
            BasesCaptured = link.BasesCaptured,
            OfficersDefeated = link.OfficersDefeated,
            FlaskUpgrades = link.FlaskUpgrades,
        };
    }

    public static LinkCampaignEntry ToLink(CampaignBattleEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return new LinkCampaignEntry(entry.AccountId, entry.CharacterId, entry.BattleKey, entry.Victory, entry.Defeat, entry.Knockouts,
            entry.BasesCaptured, entry.OfficersDefeated, entry.FlaskUpgrades, entry.Honor, entry.Elapsed.Ticks, entry.ProcessId);
    }

    public static CampaignBattleEntry ToEntry(LinkCampaignEntry link)
    {
        ArgumentNullException.ThrowIfNull(link);
        return new CampaignBattleEntry(link.AccountId, link.CharacterId, link.BattleKey, link.Victory, link.Defeat, link.Knockouts,
            link.BasesCaptured, link.OfficersDefeated, link.FlaskUpgrades, link.Honor, TimeSpan.FromTicks(link.ElapsedTicks), link.ProcessId);
    }

    /// <summary>The record of a finished battle, as the Battle side's <c>RecordCampaignBattle</c> gives it.</summary>
    public static CampaignBattleEntry Entry(CampaignBattleResult result, long battleKey, Guid gameProcessId)
    {
        ArgumentNullException.ThrowIfNull(result);
        return new CampaignBattleEntry(result.AccountId, result.CharacterId, battleKey, result.IsVictory, result.IsDefeat,
            result.KnockoutCount, result.BasesCaptured, result.OfficersDefeated, result.FlaskUpgrades, result.Honor, result.Elapsed,
            gameProcessId);
    }

    /// <summary>The front delta of a finished battle (<c>CampaignFrontProgress.Record</c> of its plan and result).</summary>
    public static LinkFrontDelta Front(CampaignBattlePlan plan, CampaignBattleResult result)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(result);
        return new LinkFrontDelta(plan.Campaign, plan.Front, plan.Side, result.IsVictory, result.IsDefeat, result.KnockoutCount);
    }

    /// <summary>The empty reward: of every Campaign battle without a Spirit (<see cref="RewardOf"/>).</summary>
    public static LinkRewards NoReward() => new(0, 0, [], 0);

    /// <summary>The reward of a finished battle: the one Spirit its winner gets (testing.spirits campaign), or none.</summary>
    public static LinkRewards RewardOf(CampaignBattleResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.Spirit == 0 ? NoReward() : NoReward() with { Items = [new LinkRewardItem(result.Spirit, 1)] };
    }

    /// <summary>The storage key of the battle's result: its town process, its battle key and its character.</summary>
    public static Guid ResultId(LinkCampaignEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return BattleResults.CampaignResultId(entry.ProcessId, entry.BattleKey, entry.CharacterId);
    }

    /// <summary>
    /// For each record a solo message carries: its link type, the fields that cross (record field → link field) and the fields that do not,
    /// each with the reason.
    /// </summary>
    internal static IReadOnlyList<LinkCoverage> Coverage { get; } =
    [
        new(typeof(CampaignBattlePlan), typeof(LinkCampaignPlan), Same(typeof(LinkCampaignPlan)), new Dictionary<string, string>
        {
            ["Participants"] = "built again from map and variant (the authored objects of the layouts)",
            ["Bases"] = "built again from map and variant (the base table of the layouts)",
            ["Sources"] = "built again from map, variant and bases (CampaignNpcPlanner draws nothing at random)",
            ["Player"] = "derived: Participants[0]",
        }),
        new(typeof(CampaignBattleResult), typeof(LinkCampaignResult), new Dictionary<string, string>
        {
            ["AccountId"] = "AccountId", ["CharacterId"] = "CharacterId", ["Campaign"] = "Campaign", ["Outcome"] = "Outcome",
            ["KnockoutCount"] = "Knockouts", ["Elapsed"] = "ElapsedTicks", ["ReturnScene"] = "ReturnScene",
            ["ReturnSpawn"] = "ReturnSpawn", ["BasesCaptured"] = "BasesCaptured", ["OfficersDefeated"] = "OfficersDefeated",
            ["FlaskUpgrades"] = "FlaskUpgrades",
        }, new Dictionary<string, string>
        {
            ["IsVictory"] = "derived: Outcome", ["IsDefeat"] = "derived: Outcome",
            ["Honor"] = "derived: K.O.s, bases, officers, flask upgrades and Outcome",
            ["Spirit"] = "crosses as the one item of SoloFinished.Rewards (RewardOf)",
        }),
        new(typeof(CampaignBattleEntry), typeof(LinkCampaignEntry), new Dictionary<string, string>
        {
            ["AccountId"] = "AccountId", ["CharacterId"] = "CharacterId", ["BattleKey"] = "BattleKey", ["Victory"] = "Victory",
            ["Defeat"] = "Defeat", ["Knockouts"] = "Knockouts", ["BasesCaptured"] = "BasesCaptured",
            ["OfficersDefeated"] = "OfficersDefeated", ["FlaskUpgrades"] = "FlaskUpgrades", ["Honor"] = "Honor",
            ["Elapsed"] = "ElapsedTicks", ["ProcessId"] = "ProcessId",
        }, new Dictionary<string, string>
        {
            ["Spirit"] = "set in town from its own plan (SpiritCampaign.TownSpiritOf); the item of SoloFinished.Rewards is only compared with it",
        }),
        new(typeof(Character), typeof(LinkCharacter), LinkCoverage.FieldsOf(typeof(LinkCharacter))
            .ToDictionary(name => name, name => name, StringComparer.Ordinal), new Dictionary<string, string>
        {
            ["Weapons"] = "only the copy it wears crosses (CreateSolo.EquippedWeapon)",
            ["OwnedWeaponIds"] = "stays in town: the battle reads the worn weapon only",
            ["HouseFurniture"] = "stays in town: no battle reads the House",
        }),
    ];

    private static Dictionary<string, string> Same(Type link) =>
        LinkCoverage.FieldsOf(link).ToDictionary(name => name, name => name, StringComparer.Ordinal);
}
