using System.Text.Json.Serialization;

namespace Legacy.Server.Battle.Split;

// The messages of an Arena, Melee Confront or Mock match placed in the Battle process (link types 0x20..0x2B).

/// <summary>A Battle admission (<see cref="BattleAdmission"/>): the town's own connection and generation, never a surrogate.</summary>
public sealed record LinkAdmission(int AccountId, int CharacterId, int RoomId, long SourceConnectionId, long Generation);

/// <summary>An authored melee object (<see cref="Game.CampaignMeleeObject"/>): a participant's spawn.</summary>
public sealed record LinkObject(ushort ObjectId, ushort Prototype, ushort X, ushort Z, byte Heading, byte Team, bool Placeholder,
    ushort Leader);

/// <summary>A scene spawn (<see cref="World.SceneSpawn"/>): where a player stood in town, and where Results returns it.</summary>
public sealed record LinkSpawn(short X, short Z, byte Height, byte Heading);

public sealed record LinkBase(byte Index, int CellX, int CellZ, int Rotation, int Walls, int Side, int Kind, int Affinity,
    int Extra, byte? AssignedType);

/// <summary>
/// A character as the battle reads it (<see cref="Domain.Character"/>): the bootstrap record (name, appearance, worn gear, weapon, ids),
/// the Force and the Musou profile (gender).
/// </summary>
public sealed record LinkCharacter(int Id, int AccountId, string Name, short Origin, byte Gender, byte BodyType, short Face,
    short Hairstyle, byte Personality, short SkinColor, short HairColor, short EyeColor, ushort HeadEquipmentId,
    ushort TorsoEquipmentId, ushort ArmsEquipmentId, ushort LegsEquipmentId, ushort CapeEquipmentId, ushort WeaponId,
    byte ServerId, int SavedAt, DateTimeOffset CreatedAt, bool FirstBattleCompleted, int EquippedWeaponInstanceId, byte Force);

/// <summary>The seven worn-gear stats of the bootstrap record, wire 24..36 (<see cref="GearStatLine"/>).</summary>
public sealed record LinkGearLine(int Attack, int Damage, int Defense, int Life, int Musou, int Speed, int Jump);

/// <summary>The lieutenant chosen in Battle Preparations (<see cref="LieutenantEntry"/>).</summary>
public sealed record LinkLieutenant(byte Index, string Name, byte Type, ushort Weapon, byte Level, byte MaxLife, byte MaxMusou,
    byte FirstSkill, byte SecondSkill, byte ThirdSkill);

/// <summary>One participant's equipment frozen at the launch (<see cref="ParticipantLoadout"/>).</summary>
public sealed record LinkLoadout(LinkCharacter Character, ushort WeaponCatalogId, ushort Life, int WeaponInstanceId, bool IsLoan,
    ushort SpecialItemId, ushort SupportItemId, byte[] Temper, LinkGearLine Gear, byte[] Resist, LinkLieutenant? Lieutenant)
{
    /// <summary>Emblem 1 of the battle copy (record wire 284), 1..3, or null for Thrust: the JSON then has no such key.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public byte? Emblem1 { get; init; }

    /// <summary>Emblem 6 of the battle copy (record wire 285), 1..5, or null for Thrust (no key).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public byte? Emblem6 { get; init; }

    /// <summary>
    /// The Loom colours of the worn torso, head, arms, legs and cape (record wire 254..258, 0..3 each), or null for none (no key).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public byte[]? GearColours { get; init; }

    /// <summary>The battle copy's element (record wire 54..56: type, level, elemental blue bars), or null for none (no key).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public byte[]? WeaponElement { get; init; }
}

/// <summary>One player of the match (<see cref="ArenaParticipant"/>).</summary>
public sealed record LinkParticipant(int Index, int AccountId, int CharacterId, string Name, byte Force, ushort WeaponId,
    LinkObject Spawn, int SourceScene, LinkSpawn? SourceSpawn, long GameConnectionId, LinkLoadout Loadout);

/// <summary>
/// What the match is played on (<see cref="ArenaRules"/>): battle mode, map, melee type, time limit, the Results title row and the bases
/// the town drew.
/// </summary>
public sealed record LinkRules(string Name, byte Mode, byte Map, byte Variant, int TimeLimitSeconds, byte Battlefield,
    LinkBase[] Bases)
{
    /// <summary>The room's objective (bootstrap wire 33), or null for a Confront: the JSON then has no such key.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public byte? Objective { get; init; }

    /// <summary>
    /// The room's Judgment with the objective (bootstrap wire 39), or null for a Confront (no key); under timeOutJudgment lobby a Confront
    /// carries it alone.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public byte? Judgment { get; init; }

    /// <summary>The room's Retreat Powerup, or null for Remain (no key).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public byte? RetreatPowerup { get; init; }

    /// <summary>The room's Forces of a match launched with one team (team 0's, team 1's; LinkRoomForces), or null (no key).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public byte[]? RoomForces { get; init; }
}

/// <summary>
/// One Battle lease the town armed for a member (its admission, its 128-byte login token, the address it logged in from) and the tick at
/// which it ends.
/// </summary>
public sealed record LinkLease(LinkAdmission Admission, byte[] Token, string Address, long ExpiresAtTick);

public sealed record CreateMatchMessage(Guid MatchId, Guid GameEpoch, Guid? StorageIdentity, int RoomId, long Generation, byte Tier,
    LinkRules Rules, LinkParticipant[] Participants, LinkLease[] Leases, Guid[] Supersedes, long DeadlineTick);

public sealed record CreatedMessage(Guid MatchId, Guid BattleEpoch, long Generation, int Seats);

public sealed record RevokeMessage(Guid MatchId, Guid GameEpoch, string Reason);

public sealed record SourceClosedMessage(Guid GameEpoch, Guid MatchId, int AccountId, int CharacterId, long SourceConnectionId,
    long Generation);

/// <summary>One seat's Results (<see cref="ArenaBattleResult"/>) without the rows, which the message carries once.</summary>
public sealed record LinkSeatResult(int AccountId, int CharacterId, int Team, byte Code, int Knockouts, int Withdrawals,
    int Honor, long ElapsedTicks, int ReturnScene, LinkSpawn? ReturnSpawn, byte Mode, byte Battlefield);

/// <summary>
/// One seat whose Results the town arms: the town's admission of the seat, the token and address of its Results login and its Results.
/// </summary>
public sealed record LinkSeatArm(LinkAdmission Admission, byte[] Token, string Address, LinkSeatResult Result);

/// <summary>A row of the Results table (<see cref="ArenaResultRow"/>).</summary>
public sealed record LinkResultRow(int Team, int AccountId, int CharacterId, string Name, int Knockouts, int Withdrawals,
    int Honor, int TotalKnockouts, int Occupied, int Upgrades, ushort WeaponId, ushort ItemId);

/// <summary>A participant of the receipt (<see cref="Persistence.ArenaMatchParticipant"/>).</summary>
public sealed record LinkReceiptParticipant(int AccountId, int CharacterId, int Team, bool Victory, bool Defeat, int Knockouts,
    int Withdrawals, int Honor, int? TotalKnockouts, int? Occupied, int? Upgrades);

/// <summary>The receipt of the match (<see cref="Persistence.ArenaMatchReceipt"/>), keyed by its match id.</summary>
public sealed record LinkReceipt(Guid MatchId, byte Mode, DateTimeOffset FinishedAt, int ElapsedSeconds, byte Code,
    int FirstTeamKnockouts, int SecondTeamKnockouts, LinkReceiptParticipant[] Participants);

/// <summary>One weapon copy the match wears (<see cref="Persistence.WeaponWearEntry"/>).</summary>
public sealed record LinkWear(int AccountId, int CharacterId, int WeaponInstanceId, int Level, int Players, ushort Support);

/// <summary>The result the town's storage applies once (<see cref="Persistence.BattleResult"/>, Arena kind), keyed by ResultId.</summary>
public sealed record LinkBattleResult(Guid ResultId, short Kind, DateTimeOffset FinishedAt, LinkReceipt? Receipt, LinkWear[] Wear);

public sealed record MatchFinishedMessage(Guid MatchId, Guid GameEpoch, Guid BattleEpoch, int RoomId, long Generation,
    long FinishedTick, long ArmByTick, LinkBattleResult? Result, LinkResultRow[] Rows, LinkSeatArm[] Arms, bool Replay);

public sealed record ArmedMessage(Guid MatchId, string Outcome, bool[] Seats);

public sealed record DurableMessage(Guid MatchId, string Outcome);

public sealed record ReturnedToGameMessage(Guid MatchId, Guid BattleEpoch, int AccountId, int CharacterId);

public sealed record MatchClosedMessage(Guid MatchId, Guid GameEpoch, Guid BattleEpoch, string Reason);

/// <summary>
/// The words the match messages carry (reasons and outcomes), each at most <see cref="LinkMatchLimits.Reason"/> characters.
/// </summary>
public static class LinkWords
{
    public const string Invalid = "invalid", Error = "error", Late = "late", ModeNotPlace = "mode", NotAccepting = "notAccepting",
        Full = "full", Lease = "lease";

    public const string Timeout = "timeout", Cancelled = "cancelled", Reconcile = "reconcile", Superseded = "superseded";

    public const string Retired = "retired", Gone = "gone", EpochGone = "epochGone", Mismatch = "mismatch";

    public const string Armed = "armed", ArmLate = "late", Replay = "replay", ArmError = "error";

    public const string Saved = "saved", AlreadySaved = "alreadySaved", Journaled = "journaled", Refused = "refused";

    public const string Linger = "linger", Revoked = "revoked", Lost = "lost";

    // Welcome live entries (kind and phase at most 12 characters each)
    public const string KindMatch = "match", PhaseWaiting = "waiting", PhasePlaying = "playing", PhaseFinished = "finished";
}

/// <summary>The outbox and cache keys of the match messages (the receiver acknowledges with the same key).</summary>
public static class LinkMatchKeys
{
    /// <summary>CreateMatch, Created, Refused, Revoke, MatchFinished, Armed, Durable and MatchClosed: the match id.</summary>
    public static string Match(Guid matchId) => matchId.ToString("N");

    /// <summary>ReturnedToGame: one per seat of a match.</summary>
    public static string Returned(Guid matchId, int characterId) => $"{matchId:N}/{characterId}";

    /// <summary>RetireSource and Retired: the town epoch, the town connection and its generation.</summary>
    public static string Retire(Guid gameEpoch, long sourceConnectionId, long generation) =>
        LinkKeys.Retire(gameEpoch, sourceConnectionId, generation);
}

/// <summary>The serialization of the match messages (System.Text.Json source generation, no reflection at run time).</summary>
[JsonSourceGenerationOptions(WriteIndented = false, DefaultIgnoreCondition = JsonIgnoreCondition.Never)]
[JsonSerializable(typeof(CreateMatchMessage))]
[JsonSerializable(typeof(CreatedMessage))]
[JsonSerializable(typeof(RevokeMessage))]
[JsonSerializable(typeof(SourceClosedMessage))]
[JsonSerializable(typeof(MatchFinishedMessage))]
[JsonSerializable(typeof(ArmedMessage))]
[JsonSerializable(typeof(DurableMessage))]
[JsonSerializable(typeof(ReturnedToGameMessage))]
[JsonSerializable(typeof(MatchClosedMessage))]
public sealed partial class LinkMatchJsonContext : JsonSerializerContext;
