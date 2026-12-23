using System.Net;
using System.Text.Json;
using Legacy.Server.Game;

namespace Legacy.Server.Battle.Split;

/// <summary>The bounds of the solo messages.</summary>
public static class LinkPveLimits
{
    /// <summary>
    /// The lowest generation of a solo admission: a generation seeded from the clock, so it never meets the room counter that starts at 1
    /// or the tutorial's (1, 1).
    /// </summary>
    public const long SeededGeneration = 1_000_000_000_000;

    /// <summary>The multiplier of the battle key: RoomId × 1 000 000 007 + Generation, as the Battle side writes its record.</summary>
    public const long BattleKeyFactor = 1_000_000_007L;

    /// <summary>The longest time limit of a Campaign battle (the room shows 18 minutes).</summary>
    public const int TimeLimitSeconds = 3600;

    /// <summary>The items of one reward.</summary>
    public const int RewardItems = 16;

    /// <summary>The JSON of one CreateSolo or SoloFinished.</summary>
    public const int MessageBytes = LinkMatchLimits.MessageBytes;

    /// <summary>The battle key of a room's launch (the record key of the battle in the town's storage).</summary>
    public static long BattleKey(int roomId, long generation) => roomId * BattleKeyFactor + generation;

    /// <summary>The first field of <paramref name="message"/> out of bounds, or null when every field is within them.</summary>
    public static string? Check(CreateSoloMessage? message)
    {
        if (message is null)
            return "message: null";
        if (message.LaunchId == Guid.Empty)
            return "LaunchId: empty";
        if (!Enum.IsDefined(message.Kind))
            return $"Kind: {(byte)message.Kind}";
        if (message.GameEpoch == Guid.Empty)
            return "GameEpoch: empty";
        if (message.GameProcessId == Guid.Empty)
            return "GameProcessId: empty";
        if (message.Lease is not { } lease)
            return "Lease: null";
        if (Admission(lease.Admission, "Lease.Admission") is { } admission)
            return admission;
        if (TokenAndAddress(lease.Token, lease.Address, "Lease") is { } secret)
            return secret;
        if (lease.ExpiresAtTick <= 0)
            return $"Lease.ExpiresAtTick: {lease.ExpiresAtTick}";
        if (message.BattleKey != BattleKey(lease.Admission.RoomId, lease.Admission.Generation))
            return $"BattleKey: {message.BattleKey} is not RoomId × {BattleKeyFactor} + Generation";
        if (message.Character is not { } character)
            return "Character: null";
        if (character.Id != lease.Admission.CharacterId || character.AccountId != lease.Admission.AccountId)
            return $"Character: character {character.Id} of account {character.AccountId} is not the admission's";
        if (Text(character.Name, LinkMatchLimits.Name, "Character.Name") is { } name)
            return name;
        if (character.WeaponId == 0)
            return "Character.WeaponId: 0 (the town gives the character its weapon before the battle)";
        if (message.EquippedWeapon is { } copy && copy.Id != character.EquippedWeaponInstanceId)
            return $"EquippedWeapon.Id: {copy.Id} is not the equipped copy {character.EquippedWeaponInstanceId}";
        if (Plan(message.Plan) is { } plan)
            return plan;
        if (message.Supersedes is { } superseded && (superseded == Guid.Empty || superseded == message.LaunchId))
            return "Supersedes: an empty id or the battle itself";
        if (BattleGearColours.Refusal(message) is { } colours)
            return colours;
        if (CampaignGearResist.Refusal(message) is { } resist)
            return resist;
        if (message.DeadlineTick <= 0)
            return $"DeadlineTick: {message.DeadlineTick}";
        return null;
    }

    /// <summary>The first field of <paramref name="message"/> out of bounds, or null.</summary>
    public static string? CheckFinished(SoloFinishedMessage? message)
    {
        if (message is null)
            return "message: null";
        if (message.LaunchId == Guid.Empty)
            return "LaunchId: empty";
        if (message.GameEpoch == Guid.Empty || message.BattleEpoch == Guid.Empty)
            return "GameEpoch or BattleEpoch: empty";
        if (message.Result is not { } result)
            return "Result: null";
        if (result.AccountId <= 0 || result.CharacterId <= 0)
            return $"Result: account {result.AccountId} character {result.CharacterId}";
        if (!Enum.IsDefined((CampaignBattleOutcome)result.Outcome))
            return $"Result.Outcome: {result.Outcome}";
        if (result.ElapsedTicks < 0 || result.BasesCaptured < 0 || result.OfficersDefeated < 0 || result.FlaskUpgrades < 0)
            return "Result: a negative time or count";
        var domain = LinkPveMap.ToResult(result);
        if (message.Entry is not { } entry)
            return "Entry: null";
        if (entry.AccountId != result.AccountId || entry.CharacterId != result.CharacterId)
            return $"Entry: character {entry.CharacterId} is not the result's {result.CharacterId}";
        if (entry.ProcessId == Guid.Empty)
            return "Entry.ProcessId: empty";
        if (entry.Victory != domain.IsVictory || entry.Defeat != domain.IsDefeat || entry.Knockouts != result.Knockouts ||
            entry.BasesCaptured != result.BasesCaptured || entry.OfficersDefeated != result.OfficersDefeated ||
            entry.FlaskUpgrades != result.FlaskUpgrades || entry.Honor != domain.Honor || entry.ElapsedTicks != result.ElapsedTicks)
            return "Entry: not the result's outcome, counts, honor or time";
        if (message.Front is not { } front)
            return "Front: null";
        if (front.Campaign != result.Campaign || front.Victory != entry.Victory || front.Defeat != entry.Defeat ||
            front.Knockouts != entry.Knockouts)
            return "Front: not the result's Campaign, outcome or K.O.s";
        if (front.Front is < 0 or >= CampaignCouncil.FrontCount || front.Side is not (0 or 1))
            return $"Front: front {front.Front} side {front.Side}";
        if (Rewards(message.Rewards) is { } rewards)
            return rewards;
        if (message.Replay)
            return message.Arm is null ? null : "Arm: a replayed result arms nothing";
        if (message.Arm is not { } arm)
            return "Arm: null";
        if (Admission(arm.Admission, "Arm.Admission") is { } admission)
            return admission;
        if (arm.Admission.AccountId != result.AccountId || arm.Admission.CharacterId != result.CharacterId)
            return $"Arm.Admission: character {arm.Admission.CharacterId} is not the result's {result.CharacterId}";
        if (BattleKey(arm.Admission.RoomId, arm.Admission.Generation) != entry.BattleKey)
            return $"Entry.BattleKey: {entry.BattleKey} is not the arming's room and generation";
        return TokenAndAddress(arm.Token, arm.Address, "Arm");
    }

    /// <summary>Whether the reward is the empty one, the only one the town takes besides the Spirit of testing.spirits campaign.</summary>
    public static bool NoReward(LinkRewards? rewards) =>
        rewards is { Gold: 0, LegacyPoints: 0, Exp: 0, Items.Length: 0 };

    /// <summary>Whether the JSON of a solo message is within <see cref="MessageBytes"/>.</summary>
    public static bool Fits<T>(T message, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info) =>
        JsonSerializer.SerializeToUtf8Bytes(message, info).Length <= MessageBytes;

    private static string? Plan(LinkCampaignPlan? plan)
    {
        if (plan is null)
            return "Plan: null";
        if (plan.Front >= CampaignCouncil.FrontCount)
            return $"Plan.Front: {plan.Front} (0..{CampaignCouncil.FrontCount - 1})";
        if (plan.Side is not (0 or 1))
            return $"Plan.Side: {plan.Side} (0..1)";
        if (plan.Map >= CampaignMeleeLayouts.MapCount)
            return $"Plan.Map: {plan.Map} (0..{CampaignMeleeLayouts.MapCount - 1})";
        if (plan.Variant >= CampaignMeleeLayouts.VariantCount)
            return $"Plan.Variant: {plan.Variant} (0..{CampaignMeleeLayouts.VariantCount - 1})";
        if (plan.TimeLimitSeconds is <= 0 or > TimeLimitSeconds)
            return $"Plan.TimeLimitSeconds: {plan.TimeLimitSeconds} (1..{TimeLimitSeconds})";
        if (plan.ReturnScene < 0)
            return $"Plan.ReturnScene: {plan.ReturnScene}";
        return null;
    }

    private static string? Rewards(LinkRewards? rewards)
    {
        if (rewards is null)
            return "Rewards: null";
        if (rewards.Items is not { } items)
            return "Rewards.Items: null";
        if (items.Length > RewardItems)
            return $"Rewards.Items: {items.Length} (0..{RewardItems})";
        if (rewards.Gold < 0 || rewards.LegacyPoints < 0 || rewards.Exp < 0 || items.Any(item => item is null || item.Count <= 0))
            return "Rewards: a negative amount or an empty item";
        return null;
    }

    private static string? Admission(LinkAdmission? admission, string name)
    {
        if (admission is null)
            return $"{name}: null";
        if (admission.AccountId <= 0 || admission.CharacterId <= 0 || admission.RoomId <= 0 || admission.SourceConnectionId <= 0)
            return $"{name}: every id is above 0";
        if (admission.Generation < SeededGeneration)
            return $"{name}.Generation: {admission.Generation} (a generation seeded from the clock, at least {SeededGeneration})";
        return null;
    }

    /// <summary>The token's length and the address's form; the line never quotes either.</summary>
    private static string? TokenAndAddress(byte[]? token, string? address, string name)
    {
        if (token is not { Length: LinkMatchLimits.Token })
            return $"{name}.Token: {token?.Length.ToString() ?? "null"} bytes ({LinkMatchLimits.Token})";
        if (address is null || address.Length > LinkMatchLimits.Address || !IPAddress.TryParse(address, out _))
            return $"{name}.Address: not an address of at most {LinkMatchLimits.Address} characters";
        return null;
    }

    private static string? Text(string? text, int limit, string name) =>
        text is null ? $"{name}: null" : text.Length > limit ? $"{name}: {text.Length} characters (0..{limit})" : null;
}
