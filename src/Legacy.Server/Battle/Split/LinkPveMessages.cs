using System.Text.Json.Serialization;
using Legacy.Server.Domain;

namespace Legacy.Server.Battle.Split;

// The messages of a Campaign battle placed in the Battle process (link types 0x30..0x38): one player, one battle.

/// <summary>What a solo battle is.</summary>
public enum LinkSoloKind : byte
{
    Campaign = 1,
}

public sealed record LinkCampaignPlan(uint Campaign, byte Battlefield, byte Front, int Side, byte OwnForce, byte EnemyForce,
    byte Map, byte Variant, int TimeLimitSeconds, int ReturnScene, LinkSpawn? ReturnSpawn);

public sealed record CreateSoloMessage(Guid LaunchId, LinkSoloKind Kind, Guid GameEpoch, Guid GameProcessId, long BattleKey,
    LinkLease Lease, LinkCharacter Character, WeaponInstance? EquippedWeapon, LinkCampaignPlan Plan, Guid? Supersedes,
    long DeadlineTick)
{
    /// <summary>
    /// The Loom colours of the worn torso, head, arms, legs and cape (record wire 254..258, 0..3 each), or null for none (no key).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public byte[]? GearColours { get; init; }
    /// <summary>
    /// The worn pieces' element resistance (record wire 57..71: type, level and bars of head, torso, arms, legs and cape), or null for none
    /// (no key).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public byte[]? GearResist { get; init; }
}

public sealed record SoloCreatedMessage(Guid LaunchId, Guid BattleEpoch, long Generation);

/// <summary>Town to Battle, at least once (Ack).</summary>
public sealed record SoloRevokeMessage(Guid LaunchId, Guid GameEpoch, string Reason);

/// <summary>The end of a Campaign battle (<see cref="CampaignBattleResult"/>) as Results and the way back read it.</summary>
public sealed record LinkCampaignResult(int AccountId, int CharacterId, uint Campaign, byte Outcome, ushort Knockouts,
    long ElapsedTicks, int ReturnScene, LinkSpawn? ReturnSpawn, int BasesCaptured, int OfficersDefeated, int FlaskUpgrades);

public sealed record LinkCampaignEntry(int AccountId, int CharacterId, long BattleKey, bool Victory, bool Defeat, int Knockouts,
    int BasesCaptured, int OfficersDefeated, int FlaskUpgrades, int Honor, long ElapsedTicks, Guid ProcessId);

/// <summary>What the battle adds to the front of the War Council (<c>CampaignFrontProgress.Record</c>).</summary>
public sealed record LinkFrontDelta(uint Campaign, int Front, int Side, bool Victory, bool Defeat, int Knockouts);

/// <summary>One item of a reward.</summary>
public sealed record LinkRewardItem(int ItemId, int Count);

/// <summary>The reward of the battle.</summary>
public sealed record LinkRewards(long Gold, long LegacyPoints, LinkRewardItem[] Items, long Exp);

/// <summary>The town's admission of the player, the token and the address of its Results login.</summary>
public sealed record LinkSoloArm(LinkAdmission Admission, byte[] Token, string Address);

public sealed record SoloFinishedMessage(Guid LaunchId, Guid GameEpoch, Guid BattleEpoch, long FinishedTick, long ArmByTick,
    LinkCampaignResult Result, LinkCampaignEntry Entry, LinkFrontDelta Front, LinkRewards Rewards, LinkSoloArm? Arm, bool Replay);

public sealed record SoloArmedMessage(Guid LaunchId, string Outcome, bool Armed);

public sealed record SoloDurableMessage(Guid LaunchId, string Outcome);

/// <summary>
/// Town to Battle, at least once (Ack) within the Results return window: the character logged in to Results, so the Battle connection of
/// its Campaign battle closes now.
/// </summary>
public sealed record SoloReturnedMessage(Guid LaunchId, Guid BattleEpoch, int AccountId, int CharacterId);

/// <summary>
/// Battle to town, at least once (Ack) for a bounded time: the battle left the Battle process (finished, revoked, superseded, lost, or
/// expired with no Battle login).
/// </summary>
public sealed record SoloClosedMessage(Guid LaunchId, Guid GameEpoch, Guid BattleEpoch, string Reason);

/// <summary>The words only the solo messages carry (the rest are <see cref="LinkWords"/>), each at most 64 characters.</summary>
public static class LinkPveWords
{
    /// <summary>Welcome live entry kind (at most 12 characters).</summary>
    public const string KindSolo = "solo";

    /// <summary>SoloRevoke: the Game connection closed before the Battle login.</summary>
    public const string SourceClosed = "sourceClosed";

    /// <summary>SoloClosed: the battle ended and its connection closed.</summary>
    public const string Finished = "finished";

    /// <summary>SoloClosed: nobody logged in before the lease ended.</summary>
    public const string Expired = "expired";

    /// <summary>SoloRefused: the Battle process's melee layouts give no battle for that map and variant.</summary>
    public const string NoPlan = "plan";
}

/// <summary>The outbox and cache keys of the solo messages (the receiver acknowledges with the same key).</summary>
public static class LinkPveKeys
{
    /// <summary>Every solo message: the launch id.</summary>
    public static string Launch(Guid launchId) => launchId.ToString("N");
}

/// <summary>The serialization of the solo messages (System.Text.Json source generation, no reflection at run time).</summary>
[JsonSourceGenerationOptions(WriteIndented = false, DefaultIgnoreCondition = JsonIgnoreCondition.Never)]
[JsonSerializable(typeof(CreateSoloMessage))]
[JsonSerializable(typeof(SoloCreatedMessage))]
[JsonSerializable(typeof(SoloRevokeMessage))]
[JsonSerializable(typeof(SoloFinishedMessage))]
[JsonSerializable(typeof(SoloArmedMessage))]
[JsonSerializable(typeof(SoloDurableMessage))]
[JsonSerializable(typeof(SoloReturnedMessage))]
[JsonSerializable(typeof(SoloClosedMessage))]
public sealed partial class LinkPveJsonContext : JsonSerializerContext;
