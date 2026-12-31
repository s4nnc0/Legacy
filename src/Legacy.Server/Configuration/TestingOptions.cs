using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>Which weapons Battle Preparations may lend for a battle, besides the character's own copies.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<WeaponTestingSet>))]
public enum WeaponTestingSet
{
    /// <summary>Only the character's own weapons (retail behaviour).</summary>
    Off,

    /// <summary>The rows the client marks released (table 4 byte 27 = 1 or 4), levels 1..5.</summary>
    Released,

    /// <summary>Every playable class 1..30 (without the placeholder 26/1), levels 1..6.</summary>
    Playable,

    /// <summary><see cref="Playable"/> and Corruption (class 31/0).</summary>
    PlayableWithCorruption,
}

/// <summary>How a player's hit is scored in a PvP battle.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<DamageTestingRule>))]
public enum DamageTestingRule
{
    /// <summary>A tenth of the target player's Life, 400 on an NPC, whatever the move.</summary>
    Flat,

    Formula,
}

/// <summary>What a vorpal hit costs.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<VorpalTestingRule>))]
public enum VorpalTestingRule
{
    /// <summary>A vorpal hit is scored like any other hit (the hit is only traced).</summary>
    Off,

    /// <summary>
    /// The vorpal minimum (15 + 5 × level: 20 for the Vorpal Orb, 25 for the True Vorpal Orb) against players, and half of it taken from
    /// the attacker's gauge per enemy struck and from a struck player's gauge.
    /// </summary>
    Half,

    /// <summary>As <see cref="Half"/>, the whole minimum taken from both gauges.</summary>
    Full,
}

/// <summary>How long the Life bar over a Confront field officer is.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<OfficerBarTestingRule>))]
public enum OfficerBarTestingRule
{
    /// <summary>The client's maximum is the server's Life (1600: a full frame of four layers).</summary>
    Long,

    /// <summary>
    /// The client's maximum is 300, the base Life of the authored officer rows (LoadData/0002/00000004.bin, type 3), so the frame is three
    /// quarters long.
    /// </summary>
    Short,

    /// <summary>
    /// As <see cref="Short"/> for every officer prototype (2..53) of the battle above 300: the supply officers 28/29/40/41 and the base
    /// officers too.
    /// </summary>
    ShortAll,
}

/// <summary>Whether the base commanders (unit 0 of every garrison) are materialized (<see cref="Battle.GarrisonPlaceholders"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<BaseCommanderTestingRule>))]
public enum BaseCommanderTestingRule
{
    /// <summary>Unit 0 of a garrison is a five-man group at the base centre.</summary>
    Spawn,

    /// <summary>Unit 0 keeps its object but is never materialized: the client builds it with no members.</summary>
    None,
}

/// <summary>What a player's gauge gains from a hit it takes (<see cref="Battle.ArenaMatch.MusouTakenRule"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<MusouTakenTestingRule>))]
public enum MusouTakenTestingRule
{
    /// <summary>The gauge's share equals the share of the Life lost.</summary>
    Share,

    /// <summary>What the attacker's move gives per enemy struck, by its power (an NPC's hit counts as power 8).</summary>
    Power,

    Off,
}

/// <summary>What the bootstrap world carries after each participant's weapon id (<see cref="Battle.WeaponTemperRecord"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<TemperTestingRule>))]
public enum TemperTestingRule
{
    /// <summary>Eleven zero bytes: every stat position of the flask ring is a timed buffer (2 + the flask's colour).</summary>
    Off,

    /// <summary>
    /// The frozen copy's own temper levels as the caps and its gains (a copy without adjustments takes the catalog's per-level rises); a
    /// loan is a fresh copy.
    /// </summary>
    Copies,

    /// <summary>As <see cref="Copies"/>, and a copy with no temper at all gets its capacity spread over the five stats.</summary>
    Spread,
}

/// <summary>Attack and Defense in a base of one's own side (<see cref="Battle.BattleBaseElements.StatPercents"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<BaseStatsTestingRule>))]
public enum BaseStatsTestingRule
{
    /// <summary>Bases change no stat in the formula damage.</summary>
    Off,

    Table,

    /// <summary>
    /// As <see cref="Table"/>, and the Attack percentage of a player's own base raises its hits on NPCs and lieutenants too; the NPCs' hits
    /// get nothing.
    /// </summary>
    TableNpc,
}

/// <summary>What a player's hit takes from an urn or an archer platform (<see cref="Battle.BattleSiegeDamage"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SiegeTestingRule>))]
public enum SiegeTestingRule
{
    /// <summary>20 a hit, ×2 with the war god's axe.</summary>
    Flat,

    Formula,
}

/// <summary>The Life the clients are sent for an NPC whose server Life is above the client's maximum.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<NpcBarsTestingRule>))]
public enum NpcBarsTestingRule
{
    /// <summary>The server's Life as it is (the client cuts it: a full bar until the fall).</summary>
    Raw,

    /// <summary>In proportion to the client's maximum (the prototype's base Life; a member 3 × base / 4).</summary>
    Proportional,
}

/// <summary>The element's share of a hit (<see cref="Battle.BattleElementDamage"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ElementDamageTestingRule>))]
public enum ElementDamageTestingRule
{
    /// <summary>An element adds nothing to the damage.</summary>
    Off,

    Table,
}

/// <summary>The usage a weapon record shows (<see cref="Game.WeaponUsageRule"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<WeaponUsageTestingRule>))]
public enum WeaponUsageTestingRule
{
    /// <summary>Each copy's own usage (retail: +1 a battle, at most 255).</summary>
    Saved,

    /// <summary>Every record shows usage 255 (Modify x/5, Grinding's gate open); the save keeps each copy's own.</summary>
    Full,
}

/// <summary>When an NPC's drop appears.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<DropTimingTestingRule>))]
public enum DropTimingTestingRule
{
    /// <summary>With the fall (event 41 in the same flush as event 7): the item lies beside the falling body.</summary>
    Immediate,

    /// <summary>When the owner's client removes the corpse (its C2S 17), at most 2 s after the fall.</summary>
    Corpse,
}

/// <summary>What worn gear adds in a PvP battle.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<GearStatsTestingRule>))]
public enum GearStatsTestingRule
{
    /// <summary>Record wire 24..36 stay zero: gear changes only the looks.</summary>
    Off,

    /// <summary>The worn pieces' catalog stats go into wire 24..36 and the server's Life, Musou, Attack, Defense, Damage.</summary>
    Worn,
}

/// <summary>What the House Wardrobe lists.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<GearClosetTestingRule>))]
public enum GearClosetTestingRule
{
    /// <summary>The +0 looks of the catalog (the Wardrobe as it is).</summary>
    Rows,

    /// <summary>Every piece the character can wear in the slot, every +level and element, strongest first, a page per opening.</summary>
    All,

    AllCapes,
}

/// <summary>The worn gear's element resistance.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<GearResistTestingRule>))]
public enum GearResistTestingRule
{
    /// <summary>Record wire 57..71 stay zero: no piece resists.</summary>
    Off,

    /// <summary>Each worn piece's built-in element goes into wire 57..71: the victim's client evades by itself.</summary>
    Client,

    /// <summary>As Client, and the attacker's element level drops by one for each resisting piece.</summary>
    Table,
}

/// <summary>Testing switches of a server that is not a retail copy.</summary>
public sealed record TestingOptions
{
    public bool TestPeriod { get; init; }

    public WeaponTestingSet Weapons { get; init; } = WeaponTestingSet.Off;

    public IReadOnlyList<string> Arsenal { get; init; } = [];

    public NpcStatsTestingRule NpcStats { get; init; } = NpcStatsTestingRule.Off;

    public DamageTestingRule Damage { get; init; } = DamageTestingRule.Flat;

    public VorpalTestingRule Vorpal { get; init; } = VorpalTestingRule.Off;

    public OfficerBarTestingRule OfficerBars { get; init; } = OfficerBarTestingRule.Long;

    public BaseCommanderTestingRule BaseCommanders { get; init; } = BaseCommanderTestingRule.Spawn;

    public MusouTakenTestingRule MusouTaken { get; init; } = MusouTakenTestingRule.Share;

    /// <summary>What a blue bar adds; off: the bars are shown only.</summary>
    public SpecialGainTestingRule SpecialGain { get; init; } = SpecialGainTestingRule.Off;

    /// <summary>
    /// Under temper spread, the caps and Weapon Info levels of a partly tempered copy (<see cref="TemperFillTestingRule"/>); off: its saved
    /// levels only.
    /// </summary>
    public TemperFillTestingRule TemperFill { get; init; } = TemperFillTestingRule.Off;

    public TemperTestingRule Temper { get; init; } = TemperTestingRule.Off;

    /// <summary>The temper bytes of a PvP room row, wire 83..87 (<see cref="RoomTemperTestingRule"/>); off: zero in every row.</summary>
    public RoomTemperTestingRule RoomTemper { get; init; } = RoomTemperTestingRule.Off;

    /// <summary>Which team a Mock Battle joiner takes; fewest: side byte 0 only, the team with fewer players.</summary>
    public MockSidesTestingRule MockSides { get; init; } = MockSidesTestingRule.Fewest;

    public bool UniversalMockBattles { get; init; }

    /// <summary>When an Arena, Melee or Mock Battle room counts down; bothTeams: a player in each team.</summary>
    public RoomStartTestingRule RoomStart { get; init; } = RoomStartTestingRule.BothTeams;

    /// <summary>
    /// Timed respects Short/Long, shares a deadline, and begins the final countdown at expiry even if players are unready.
    /// </summary>
    public RoomPreparationTestingRule RoomPreparation { get; init; } = RoomPreparationTestingRule.Legacy;

    /// <summary>Keep the selected test-period bodyguard or mount per account and character.</summary>
    public CompanionAssignmentsTestingRule CompanionAssignments { get; init; } = CompanionAssignmentsTestingRule.Transient;

    /// <summary>
    /// Which Forces meet in the Arena (<see cref="ArenaForcesTestingRule"/>); any: one row of the own Force, every room listed, the team
    /// with fewer players.
    /// </summary>
    public ArenaForcesTestingRule ArenaForces { get; init; } = ArenaForcesTestingRule.Any;

    /// <summary>Which terrains the Arena offers (<see cref="ArenaMapsTestingRule"/>); shuiXian: Shui Xian Village (map 17) alone.</summary>
    public ArenaMapsTestingRule ArenaMaps { get; init; } = ArenaMapsTestingRule.ShuiXian;

    /// <summary>How long an Arena battle lasts (<see cref="ArenaTimeTestingRule"/>); retail: six minutes.</summary>
    public ArenaTimeTestingRule ArenaTime { get; init; } = ArenaTimeTestingRule.Retail;

    /// <summary>
    /// The Retreat Powerup of a Mock or Melee room (<see cref="RetreatPowerupTestingRule"/>); remain: every such room Remain.
    /// </summary>
    public RetreatPowerupTestingRule RetreatPowerup { get; init; } = RetreatPowerupTestingRule.Remain;

    public BaseStatsTestingRule BaseStats { get; init; } = BaseStatsTestingRule.Off;

    public SiegeTestingRule Siege { get; init; } = SiegeTestingRule.Flat;

    public ElementDamageTestingRule ElementDamage { get; init; } = ElementDamageTestingRule.Off;

    /// <summary>Whether a wind hit on a player sends the slow, event 58 kind 5 (<see cref="WindSlowTestingRule"/>); off: nothing.</summary>
    public WindSlowTestingRule WindSlow { get; init; } = WindSlowTestingRule.Off;

    /// <summary>The Life an NPC's hit takes from a player; sixteenth: a sixteenth of the Life maximum without the gear's Life.</summary>
    public NpcHitTestingRule NpcHit { get; init; } = NpcHitTestingRule.Sixteenth;

    public NpcBarsTestingRule NpcBars { get; init; } = NpcBarsTestingRule.Raw;

    public FillInTestingRule FillIns { get; init; } = FillInTestingRule.Off;

    /// <summary>Which battles get fill-ins (<see cref="FillInBattlesTestingRule"/>); melee: a Melee Confront only.</summary>
    public FillInBattlesTestingRule FillInBattles { get; init; } = FillInBattlesTestingRule.Melee;

    /// <summary>Who owns the fill-ins of the team with no player (<see cref="FillInDriversTestingRule"/>); team: none.</summary>
    public FillInDriversTestingRule FillInDrivers { get; init; } = FillInDriversTestingRule.Team;

    /// <summary>
    /// Which PvP entry rows open after the First Battle under scenario 10 (<see cref="ScenarioPvpEntriesTestingRule"/>); closed: none.
    /// </summary>
    public ScenarioPvpEntriesTestingRule ScenarioPvpEntries { get; init; } = ScenarioPvpEntriesTestingRule.Closed;

    /// <summary>The Honor of a finished PvP battle (<see cref="BattleRewardsTestingRule"/>); off: the arena record only.</summary>
    public BattleRewardsTestingRule BattleRewards { get; init; } = BattleRewardsTestingRule.Off;

    /// <summary>Header byte 0 of a Mock Battle's Results (<see cref="MockResultsTestingRule"/>); battle: 5.</summary>
    public MockResultsTestingRule MockResults { get; init; } = MockResultsTestingRule.Battle;

    /// <summary>
    /// The rank suffix +56 of a Melee's and an Arena's Results rows (<see cref="ResultsRankTestingRule"/>); off: 0 unless
    /// testing.battleRewards retail writes it.
    /// </summary>
    public ResultsRankTestingRule ResultsRank { get; init; } = ResultsRankTestingRule.Off;

    /// <summary>
    /// The Forces the PvP rows offer under scenario 10 (<see cref="ScenarioPvpWorldTestingRule"/>); preview: the Campaign world's.
    /// </summary>
    public ScenarioPvpWorldTestingRule ScenarioPvpWorld { get; init; } = ScenarioPvpWorldTestingRule.Preview;

    /// <summary>
    /// A Confront team whose players have all left after the launch (<see cref="EmptiedTeamTestingRule"/>); wait: its COMs keep it in.
    /// </summary>
    public EmptiedTeamTestingRule EmptiedTeam { get; init; } = EmptiedTeamTestingRule.Wait;

    public WeaponUsageTestingRule WeaponUsage { get; init; } = WeaponUsageTestingRule.Saved;

    public DropTimingTestingRule DropTiming { get; init; } = DropTimingTestingRule.Immediate;

    public WeaponBasicTestingRule WeaponBasic { get; init; } = WeaponBasicTestingRule.Off;

    public GearStatsTestingRule GearStats { get; init; } = GearStatsTestingRule.Off;

    public GearClosetTestingRule GearCloset { get; init; } = GearClosetTestingRule.Rows;

    /// <summary>Tailor > Gear (task 129).</summary>
    public bool TailorGearPreview { get; init; }

    /// <summary>The gear slots a body part; off: capacity 0 and the closet's 89-row fixed page.</summary>
    public GearSlotsTestingRule GearSlots { get; init; } = GearSlotsTestingRule.Off;

    /// <summary>
    /// Which closet rows a Wardrobe opening sends (<see cref="GearClosetPagesTestingRule"/>); rotate: the next page at every opening.
    /// </summary>
    public GearClosetPagesTestingRule GearClosetPages { get; init; } = GearClosetPagesTestingRule.Rotate;

    public GearResistTestingRule GearResist { get; init; } = GearResistTestingRule.Off;

    public ServerItemTestingRule ServerItems { get; init; } = ServerItemTestingRule.None;

    /// <summary>
    /// The base of a support item's Honor and the total in Character Info (<see cref="SupportEffectsTestingRule"/>); off: a win 3 or 2,
    /// else 1, and no total.
    /// </summary>
    public SupportEffectsTestingRule SupportEffects { get; init; } = SupportEffectsTestingRule.Off;

    public ItemLoanTestingRule ItemLoans { get; init; } = ItemLoanTestingRule.Off;

    /// <summary>
    /// The special and support item ids Battle Preparations shows and lends to nobody (<see cref="Game.PreparationHiddenItems"/>); empty:
    /// every list.
    /// </summary>
    public IReadOnlyList<ushort> HiddenItems { get; init; } = [];

    public TroopSurvivorTestingRule TroopSurvivors { get; init; } = TroopSurvivorTestingRule.Retire;

    /// <summary>Which survivors hold a kept formation's return; off: every standing survivor.</summary>
    public SurvivorHoldTestingRule SurvivorHold { get; init; } = SurvivorHoldTestingRule.Off;

    /// <summary>
    /// What every seat's whole map is told of a soldier formation; off: no event 20, event 15 only with a returned formation's event 29.
    /// </summary>
    public TroopMapTestingRule TroopMap { get; init; } = TroopMapTestingRule.Off;

    public NpcRetireTestingRule NpcRetire { get; init; } = NpcRetireTestingRule.Home;

    /// <summary>Which waiting groups take the shared NPC roles when two or more players share them in a Confront match; off.</summary>
    public TroopShareTestingRule TroopShare { get; init; } = TroopShareTestingRule.Off;

    public NpcStreamingTestingRule NpcStreaming { get; init; } = NpcStreamingTestingRule.Radius;

    /// <summary>What a blocked player asks for under nearest / garrison streaming; head.</summary>
    public NpcAskTestingRule NpcAsk { get; init; } = NpcAskTestingRule.Head;
    /// <summary>Where a returned troop formation stands in a player's wanted list under nearest / garrison streaming; queue.</summary>
    public TroopReturnTestingRule TroopReturn { get; init; } = TroopReturnTestingRule.Queue;

    /// <summary>Whether the last NPC roles are kept for the groups around a player under nearest / garrison streaming; full.</summary>
    public TroopSpawnTestingRule TroopSpawn { get; init; } = TroopSpawnTestingRule.Full;

    /// <summary>When a defeated field soldier formation comes back; off: 15 s after its captain.</summary>
    public TroopRespawnTestingRule TroopRespawn { get; init; } = TroopRespawnTestingRule.Off;

    /// <summary>Whether a Troops base sends its squads back from a reserve of 60 per owner; off: without end.</summary>
    public TroopBaseReserveTestingRule TroopBaseReserve { get; init; } = TroopBaseReserveTestingRule.Off;

    public LieutenantTestingRule Lieutenants { get; init; } = LieutenantTestingRule.Off;

    public LieutenantChoiceTestingRule LieutenantChoice { get; init; } = LieutenantChoiceTestingRule.Off;

    public LieutenantPlaceTestingRule LieutenantPlace { get; init; } = LieutenantPlaceTestingRule.Row;

    public LieutenantCommandTestingRule LieutenantCommands { get; init; } = LieutenantCommandTestingRule.Off;

    public DisconnectTestingRule Disconnects { get; init; } = DisconnectTestingRule.Forfeit;

    public NpcViewsTestingRule NpcViews { get; init; } = NpcViewsTestingRule.Shared;

    /// <summary>
    /// How long an NPC role the world gave up waits before another group takes it (<see cref="RoleQuarantineTestingRule"/>); twoSeconds: 2
    /// s.
    /// </summary>
    public RoleQuarantineTestingRule RoleQuarantine { get; init; } = RoleQuarantineTestingRule.TwoSeconds;

    public NpcSlotTestingRule NpcSlots { get; init; } = NpcSlotTestingRule.Trust;

    /// <summary>
    /// How the NPC field logs a base's garrison under nearest / garrison streaming; lines: a garrison: line each step it waits.
    /// </summary>
    public GarrisonLogTestingRule GarrisonLog { get; init; } = GarrisonLogTestingRule.Lines;

    public CaptureFallTestingRule CaptureFall { get; init; } = CaptureFallTestingRule.Vanish;

    public PushArmingTestingRule PushArming { get; init; } = PushArmingTestingRule.Off;

    public BattleLogTestingRule BattleLog { get; init; } = BattleLogTestingRule.Legacy;

    public LieutenantGateTestingRule LieutenantGate { get; init; } = LieutenantGateTestingRule.Off;

    public LieutenantKillTestingRule LieutenantKills { get; init; } = LieutenantKillTestingRule.Bare;

    /// <summary>
    /// What a player's lieutenant leaves when an enemy player fells it (<see cref="LieutenantDropTestingRule"/>); off: nothing.
    /// </summary>
    public LieutenantDropTestingRule LieutenantDrop { get; init; } = LieutenantDropTestingRule.Off;

    public TimeOutJudgmentTestingRule TimeOutJudgment { get; init; } = TimeOutJudgmentTestingRule.Knockouts;

    public WeaponDurabilityTestingRule WeaponDurability { get; init; } = WeaponDurabilityTestingRule.Raw;

    public BaseElementCaptureTestingRule BaseElementCapture { get; init; } = BaseElementCaptureTestingRule.Orb;

    public LieutenantCreditTestingRule LieutenantCredit { get; init; } = LieutenantCreditTestingRule.None;

    public NpcCreditTestingRule NpcCredit { get; init; } = NpcCreditTestingRule.None;

    public FenceTestingRule Fences { get; init; } = FenceTestingRule.Solid;

    /// <summary>How many of one item a character may hold; five: 5 of an item, gems 50, Ore 255.</summary>
    public ItemStacksTestingRule ItemStacks { get; init; } = ItemStacksTestingRule.Five;

    public WallTestingRule Walls { get; init; } = WallTestingRule.Solid;

    /// <summary>
    /// Whether the Gunpowder Cases (kind 20, 70 Life) break and burn (<see cref="MapObjectsTestingRule"/>); ignore: hits are ignored.
    /// </summary>
    public MapObjectsTestingRule MapObjects { get; init; } = MapObjectsTestingRule.Ignore;

    /// <summary>
    /// Whether the base machines (kinds 4/6/7, 500 Life) break (<see cref="MachineTestingRule"/>); solid: hits are ignored.
    /// </summary>
    public MachineTestingRule Machines { get; init; } = MachineTestingRule.Solid;

    /// <summary>
    /// Whether hits on a Boundary Marker take its barrier group (<see cref="BoundaryTestingRule"/>); solid: hits are ignored.
    /// </summary>
    public BoundaryTestingRule Boundaries { get; init; } = BoundaryTestingRule.Solid;

    /// <summary>
    /// The House furniture of a new character (<see cref="HouseLayoutTestingRule"/>); starter: no rows, the configured starter roster.
    /// </summary>
    public HouseLayoutTestingRule HouseLayout { get; init; } = HouseLayoutTestingRule.Starter;

    public MusouMinimumTestingRule MusouMinimum { get; init; } = MusouMinimumTestingRule.Formula;

    public VorpalDamageTestingRule VorpalDamage { get; init; } = VorpalDamageTestingRule.Floor;

    /// <summary>How the level of a vorpal hit is counted; orb: the level of the one source that gave the hit its vorpal.</summary>
    public VorpalLevelsTestingRule VorpalLevels { get; init; } = VorpalLevelsTestingRule.Orb;

    public TroopMeterTestingRule TroopMeter { get; init; } = TroopMeterTestingRule.Hundred;

    public SupplyElementTestingRule SupplyElement { get; init; } = SupplyElementTestingRule.Lightning;

    public CounterElementTestingRule CounterElement { get; init; } = CounterElementTestingRule.Off;

    public NpcRecoveryTestingRule NpcRecovery { get; init; } = NpcRecoveryTestingRule.Element;

    public SupplyDropTestingRule SupplyDrop { get; init; } = SupplyDropTestingRule.Chests;

    /// <summary>What a field officer without a chest drops (<see cref="OfficerDropTestingRule"/>); buns: two meat buns.</summary>
    public OfficerDropTestingRule OfficerDrop { get; init; } = OfficerDropTestingRule.Buns;

    /// <summary>What a field captain drops (<see cref="CaptainDropTestingRule"/>); fifths: the roll of 5.</summary>
    public CaptainDropTestingRule CaptainDrop { get; init; } = CaptainDropTestingRule.Fifths;

    /// <summary>The named officers of each side that carry a chest (<see cref="ChestOfficersTestingRule"/>).</summary>
    public ChestOfficersTestingRule ChestOfficers { get; init; } = ChestOfficersTestingRule.Table;

    public BaseTypesTestingRule BaseTypes { get; init; } = BaseTypesTestingRule.Kind;

    /// <summary>The starting elements of a melee battle's ordinary bases; white: element 0 for every one.</summary>
    public BaseElementsTestingRule BaseElements { get; init; } = BaseElementsTestingRule.White;

    public ReviveDelayTestingRule ReviveDelay { get; init; } = ReviveDelayTestingRule.Server;

    /// <summary>When a battle ends after its time limit or its tenth commander K.O.; off: at once.</summary>
    public EndSettleTestingRule EndSettle { get; init; } = EndSettleTestingRule.Off;

    /// <summary>When the other clients get a fall's withdrawal, event 19; revive: with the return.</summary>
    public WithdrawTimingTestingRule WithdrawTiming { get; init; } = WithdrawTimingTestingRule.Revive;

    public AccountTestingRule Accounts { get; init; } = AccountTestingRule.Manual;

    public NewCharacterTestingRule NewCharacters { get; init; } = NewCharacterTestingRule.Tutorial;

    public CrateTestingRule Crates { get; init; } = CrateTestingRule.Table;

    public EmptyMatchTestingRule EmptyMatch { get; init; } = EmptyMatchTestingRule.End;

    public FillInCombatTestingRule FillInCombat { get; init; } = FillInCombatTestingRule.Off;

    public NpcHitTraceTestingRule NpcHitTrace { get; init; } = NpcHitTraceTestingRule.Off;

    public AiSeedTestingRule AiSeed { get; init; } = AiSeedTestingRule.Zero;

    /// <summary>
    /// What a fill-in's fall and a fill-in's K.O. of a player count for; commander: the commander K.O. and the team points.
    /// </summary>
    public FillInCreditTestingRule FillInCredit { get; init; } = FillInCreditTestingRule.Commander;

    public FillInHitTestingRule FillInHit { get; init; } = FillInHitTestingRule.Off;

    public AdvanceEffectsTestingRule AdvanceEffects { get; init; } = AdvanceEffectsTestingRule.Off;

    /// <summary>Whom a Wither in force locks (<see cref="WitherLockTestingRule"/>); others: every player but the user.</summary>
    public WitherLockTestingRule WitherLock { get; init; } = WitherLockTestingRule.Others;

    /// <summary>When advance type 15's doubled Life maximum ends; match: never in the match, no event 23.</summary>
    public LifeTwiceTestingRule LifeTwice { get; init; } = LifeTwiceTestingRule.Match;

    public LuckTestingRule Luck { get; init; } = LuckTestingRule.Fixed;

    public MusouRegenTestingRule MusouRegen { get; init; } = MusouRegenTestingRule.Off;

    /// <summary>
    /// Which seats get events 30 and 31 of an NPC role and its event 36 (<see cref="OwnerEventsTestingRule"/>); all: every seat the path
    /// names.
    /// </summary>
    public OwnerEventsTestingRule OwnerEvents { get; init; } = OwnerEventsTestingRule.All;

    /// <summary>Who owns the NPC groups of a client that has gone silent (<see cref="SilentOwnerTestingRule"/>); keep: it does.</summary>
    public SilentOwnerTestingRule SilentOwner { get; init; } = SilentOwnerTestingRule.Keep;

    /// <summary>When event 38 may reach a seat for a role (<see cref="RoleEventsTestingRule"/>); legacy: any connected seat.</summary>
    public RoleEventsTestingRule RoleEvents { get; init; } = RoleEventsTestingRule.Legacy;

    /// <summary>Whether a burning actor loses Life; off: the flame is its owner's alone, no Life.</summary>
    public BurnTestingRule Burn { get; init; } = BurnTestingRule.Off;

    /// <summary>Which hits light an NPC under burn ticks (<see cref="BurnPathsTestingRule"/>); off: only a player's hit.</summary>
    public BurnPathsTestingRule BurnPaths { get; init; } = BurnPathsTestingRule.Off;

    /// <summary>Whether a battle has weather; off: every battle clear.</summary>
    public WeatherTestingRule Weather { get; init; } = WeatherTestingRule.Off;

    /// <summary>What the weather does to the element's share and the burn; off: nothing.</summary>
    public WeatherDamageTestingRule WeatherDamage { get; init; } = WeatherDamageTestingRule.Off;

    /// <summary>Whether a player's own freeze (C2S 16 of role 0) reaches the other clients as event 40; off: only counted.</summary>
    public ElementStatesTestingRule ElementStates { get; init; } = ElementStatesTestingRule.Off;

    public GuardAdvancesTestingRule GuardAdvances { get; init; } = GuardAdvancesTestingRule.Off;

    /// <summary>When the Elemental Guard's echo goes out after the request (<see cref="GuardEchoTestingRule"/>); oneSecond: 1 s.</summary>
    public GuardEchoTestingRule GuardEcho { get; init; } = GuardEchoTestingRule.OneSecond;

    /// <summary>Whether a held Elemental Guard costs Musou (<see cref="GuardDrainTestingRule"/>); off: no drain.</summary>
    public GuardDrainTestingRule GuardDrain { get; init; } = GuardDrainTestingRule.Off;

    /// <summary>The Life the server gives in a battle, one source per flag (<see cref="HealTestingRule"/>); none: every source.</summary>
    public HealTestingRule Heal { get; init; } = HealTestingRule.None;

    public SpiritsTestingRule Spirits { get; init; } = SpiritsTestingRule.None;

    public LeechTestingRule Leech { get; init; } = LeechTestingRule.Fifth;

    public BattlePhraseTestingRule BattlePhrases { get; init; } = BattlePhraseTestingRule.Off;

    public MeleeRowsTestingRule MeleeRows { get; init; } = MeleeRowsTestingRule.Placeholder;

    /// <summary>The terrains and time limits of the Melee and the Mock Battle.</summary>
    public MeleeMapsTestingRule MeleeMaps { get; init; } = MeleeMapsTestingRule.Today;

    /// <summary>
    /// Randomize authored field layouts once per PvP battle (<see cref="RandomBattleLayoutsTestingRule"/>); off: every battle its map's
    /// fixed variant.
    /// </summary>
    public RandomBattleLayoutsTestingRule RandomBattleLayouts { get; init; } = RandomBattleLayoutsTestingRule.Off;

    /// <summary>
    /// The Melee objectives a Melee or Mock room keeps (<see cref="MeleeModesTestingRule"/>); none: every room a Confront.
    /// </summary>
    public MeleeModesTestingRule MeleeModes { get; init; } = MeleeModesTestingRule.None;

    public LieutenantSkillsTestingRule LieutenantSkills { get; init; } = LieutenantSkillsTestingRule.Off;

    public MatchClockTestingRule MatchClock { get; init; } = MatchClockTestingRule.Stop;

    /// <summary>How often the clock of a PvP battle looks at it (<see cref="BattleTickTestingRule"/>); four: every 250 ms.</summary>
    public BattleTickTestingRule BattleTick { get; init; } = BattleTickTestingRule.Four;

    /// <summary>
    /// Whether the bomb of Iron Rod's Jump Charge (attack 214) that a teammate's own client reports takes its Life
    /// (<see cref="FriendlyBombsTestingRule"/>); off: refused as a hit between teammates.
    /// </summary>
    public FriendlyBombsTestingRule FriendlyBombs { get; init; } = FriendlyBombsTestingRule.Off;

    /// <summary>
    /// The Status (rank) the packets give the client for the player; none: 0, Recruit, in 03:01, the own 03:0F, 03:12 and Broker search.
    /// </summary>
    public CharacterStatusTestingRule CharacterStatus { get; init; } = CharacterStatusTestingRule.None;

    /// <summary>
    /// The force table under the place name in plazas and houses (<see cref="TownForceTableTestingRule"/>); off: 03:01 carries no rows
    /// (wire 51 = 0).
    /// </summary>
    public TownForceTableTestingRule TownForceTable { get; init; } = TownForceTableTestingRule.Off;

    /// <summary>
    /// The server's clock, seasons and weather in a town (<see cref="TownWeatherTestingRule"/>); off: no 79:01 and the 03:01 time bytes of
    /// before.
    /// </summary>
    public TownWeatherTestingRule TownWeather { get; init; } = TownWeatherTestingRule.Off;

    public BlacksmithTestingRule Blacksmith { get; init; } = BlacksmithTestingRule.None;

    /// <summary>
    /// The emblems of the battle's weapon copy in an Arena or Confront battle (<see cref="WeaponEmblemsTestingRule"/>); off: Thrust and
    /// Thrust.
    /// </summary>
    public WeaponEmblemsTestingRule WeaponEmblems { get; init; } = WeaponEmblemsTestingRule.Off;

    /// <summary>Modify ▸ Basic Value and Increase Value under the flag modify; off: both refused.</summary>
    public ModifyValuesTestingRule ModifyValues { get; init; } = ModifyValuesTestingRule.Off;

    /// <summary>What Modify ▸ Emblem uses of a copy's modification points; retail: 2 points.</summary>
    public EmblemPointsTestingRule EmblemPoints { get; init; } = EmblemPointsTestingRule.Retail;

    /// <summary>The House Forge's Add Element and the Antiques Dealer's Ore; off: neither.</summary>
    public ForgeTestingRule Forge { get; init; } = ForgeTestingRule.Off;

    /// <summary>The House's Large Forge; off: no furniture is given.</summary>
    public ForgeFurnitureTestingRule ForgeFurniture { get; init; } = ForgeFurnitureTestingRule.Off;

    /// <summary>The battle copy's element in an Arena or Confront battle; off: none.</summary>
    public WeaponElementTestingRule WeaponElement { get; init; } = WeaponElementTestingRule.Off;

    /// <summary>What a character's wallet reads back as; off: the saved gold and Legacy Points.</summary>
    public TestWalletTestingRule TestWallet { get; init; } = TestWalletTestingRule.Off;

    /// <summary>The Ore of the Forge, the Antiques Dealer, Grinding, Elemental Repair and the Loom; off: the saved Ore.</summary>
    public OresTestingRule Ores { get; init; } = OresTestingRule.Off;

    /// <summary>The House Loom's element scrolls; off: the saved scrolls.</summary>
    public LoomScrollsTestingRule LoomScrolls { get; init; } = LoomScrollsTestingRule.Off;

    /// <summary>
    /// How often a Temper grants a special upgrade, a blue bar; retail: a roll below 15 of 226 under blacksmith specials.
    /// </summary>
    public SpecialChanceTestingRule SpecialChance { get; init; } = SpecialChanceTestingRule.Retail;

    /// <summary>Expert Grinding 383 at the Blacksmith; off: no Grinding row and no catalog change.</summary>
    public GrindingTestingRule Grinding { get; init; } = GrindingTestingRule.Off;

    /// <summary>What the Blacksmith's Temper costs; retail: the client's price and L+1 gems, both taken.</summary>
    public BlacksmithCostTestingRule BlacksmithCost { get; init; } = BlacksmithCostTestingRule.Retail;

    /// <summary>What the Character panel's 03:12 record carries; empty: the entity 0x100 and zeros.</summary>
    public CharacterInfoTestingRule CharacterInfo { get; init; } = CharacterInfoTestingRule.Empty;

    /// <summary>
    /// Battle Preparations in a Campaign front's room; off: task 7 refused, task 6 unanswered and 080C refused by the Arena's handler.
    /// </summary>
    public CampaignPreparationTestingRule CampaignPreparation { get; init; } = CampaignPreparationTestingRule.Off;

    public LogSinkTestingRule LogSink { get; init; } = LogSinkTestingRule.Console;

    public PacketLogTestingRule PacketLog { get; init; } = PacketLogTestingRule.All;

    public BattleWritesTestingRule BattleWrites { get; init; } = BattleWritesTestingRule.PerPacket;

    /// <summary>Whether the server measures its own runtime (<see cref="RuntimeProbeTestingRule"/>); off: nothing runs.</summary>
    public RuntimeProbeTestingRule RuntimeProbe { get; init; } = RuntimeProbeTestingRule.Off;

    /// <summary>
    /// Whether the server measures the waits on the town's shared locks (<see cref="LockProbeTestingRule"/>); off: nothing runs.
    /// </summary>
    public LockProbeTestingRule LockProbe { get; init; } = LockProbeTestingRule.Off;

    public ReturnLeaseTestingRule ReturnLease { get; init; } = ReturnLeaseTestingRule.Strict;

    public GameLifetimeTestingRule GameLifetime { get; init; } = GameLifetimeTestingRule.Capped;

    public MarketPanelTestingRule MarketPanels { get; init; } = MarketPanelTestingRule.SwallowFirst;

    public PeerRecordsTestingRule PeerRecords { get; init; } = PeerRecordsTestingRule.Direct;

    public DuplicateLoginTestingRule DuplicateLogin { get; init; } = DuplicateLoginTestingRule.Allow;

    public ClickMenuTestingRule ClickMenus { get; init; } = ClickMenuTestingRule.Sticky;

    public AcceptHandoffTestingRule AcceptHandoff { get; init; } = AcceptHandoffTestingRule.Inline;

    public LoginLinkTestingRule LoginLink { get; init; } = LoginLinkTestingRule.Fixed;

    public BattleLinkTestingRule BattleLink { get; init; } = BattleLinkTestingRule.None;

    public SourceRetireTestingRule SourceRetire { get; init; } = SourceRetireTestingRule.Inline;

    /// <summary>
    /// The close of a finished Battle connection after the Results login (<see cref="BattleRetireCloseTestingRule"/>); legacy.
    /// </summary>
    public BattleRetireCloseTestingRule BattleRetireClose { get; init; } = BattleRetireCloseTestingRule.Legacy;

    public GamePushesTestingRule GamePushes { get; init; } = GamePushesTestingRule.TaskPerPush;

    public BattleLocksTestingRule BattleLocks { get; init; } = BattleLocksTestingRule.Legacy;

    public RoomLeaveTestingRule RoomLeave { get; init; } = RoomLeaveTestingRule.Prune;

    public RoomPagesTestingRule RoomPages { get; init; } = RoomPagesTestingRule.Legacy;

    public StrayRoomPagesTestingRule StrayRoomPages { get; init; } = StrayRoomPagesTestingRule.Unanswered;

    public TownFixesTestingRule TownFixes { get; init; } = TownFixesTestingRule.None;

    /// <summary>How many weapons a character holds (<see cref="ArmorySlotsTestingRule"/>); four: the Armory's 4.</summary>
    public ArmorySlotsTestingRule ArmorySlots { get; init; } = ArmorySlotsTestingRule.Four;

    public ArsenalTemperTestingRule ArsenalTemper { get; init; } = ArsenalTemperTestingRule.Lost;

    /// <summary>List only stored copies for arsenal characters in the Armory, Weapons and Battle Preparations.</summary>
    public bool ArsenalOwnedOnly { get; init; }

    /// <summary>The rank of each testing-arsenal line (<see cref="ArsenalRankTestingRule"/>); mixed: line k at rank k mod 6.</summary>
    public ArsenalRankTestingRule ArsenalRank { get; init; } = ArsenalRankTestingRule.Mixed;

    /// <summary>Weapons bought, sold and discarded for gold; off: none.</summary>
    public WeaponShopTestingRule WeaponShop { get; init; } = WeaponShopTestingRule.Off;

    public BrokerWeaponsTestingRule BrokerWeapons { get; init; } = BrokerWeaponsTestingRule.ReleasedOnly;

    public SceneEntryTestingRule SceneEntry { get; init; } = SceneEntryTestingRule.Legacy;

    public HitAuditTestingRule HitAudit { get; init; } = HitAuditTestingRule.Off;

    public RoomPushesTestingRule RoomPushes { get; init; } = RoomPushesTestingRule.Loose;

    /// <summary>
    /// What a Game or Battle handler's exception does to its connection (<see cref="FaultContainmentTestingRule"/>); off: it closes.
    /// </summary>
    public FaultContainmentTestingRule FaultContainment { get; init; } = FaultContainmentTestingRule.Off;

    /// <summary>
    /// Under faultContainment: contain, whether a storage failure counts toward the budget and the quarantine
    /// (<see cref="StorageFaultsTestingRule"/>); budget: it does.
    /// </summary>
    public StorageFaultsTestingRule StorageFaults { get; init; } = StorageFaultsTestingRule.Budget;

    /// <summary>
    /// Where the Battle probe 00:01 takes the owner from (<see cref="BattleAdmissionTestingRule"/>); storage: a storage read.
    /// </summary>
    public BattleAdmissionTestingRule BattleAdmission { get; init; } = BattleAdmissionTestingRule.Storage;

    /// <summary>
    /// Where the Game login 00:01 takes the owner from (<see cref="GameAdmissionTestingRule"/>); storage: a storage read.
    /// </summary>
    public GameAdmissionTestingRule GameAdmission { get; init; } = GameAdmissionTestingRule.Storage;

    /// <summary>
    /// What a storage failure at Login 01:01 and 03:01 does (<see cref="LoginStorageTestingRule"/>); close: the connection closes.
    /// </summary>
    public LoginStorageTestingRule LoginStorage { get; init; } = LoginStorageTestingRule.Close;

    /// <summary>Byte 8 of the five Game endpoints of 02:03 (<see cref="ServerListKeysTestingRule"/>); index: 1..5.</summary>
    public ServerListKeysTestingRule ServerListKeys { get; init; } = ServerListKeysTestingRule.Index;

    public CreationKeyTestingRule CreationKey { get; init; } = CreationKeyTestingRule.Zero;

    /// <summary>
    /// The characters an account may hold and the slots its 01:01 shows (<see cref="CharacterSlotsTestingRule"/>); five: five.
    /// </summary>
    public CharacterSlotsTestingRule CharacterSlots { get; init; } = CharacterSlotsTestingRule.Five;

    /// <summary>
    /// The same character name on different origins, under testing.originSuffix origin (<see cref="SameNameTestingRule"/>); off: a name is
    /// unique.
    /// </summary>
    public SameNameTestingRule SameName { get; init; } = SameNameTestingRule.Off;

    /// <summary>
    /// The length and letters of a character's name (<see cref="CharacterNamesTestingRule"/>); bytes30: 1..30 bytes, sent whole.
    /// </summary>
    public CharacterNamesTestingRule CharacterNames { get; init; } = CharacterNamesTestingRule.Bytes30;

    /// <summary>
    /// The look, origin and force of a new character, and what is sent for a stored one (<see cref="CreationValidationTestingRule"/>); off:
    /// as they come.
    /// </summary>
    public CreationValidationTestingRule CreationValidation { get; init; } = CreationValidationTestingRule.Off;

    /// <summary>
    /// What a Game connection may send before its login (<see cref="PreAuthSceneTestingRule"/>); off: every packet runs its handler.
    /// </summary>
    public PreAuthSceneTestingRule PreAuthScene { get; init; } = PreAuthSceneTestingRule.Off;

    /// <summary>
    /// What a Game scene change (00:01 and the loading steps after it) does while the storage fails
    /// (<see cref="GameLoginStorageTestingRule"/>); close: a storage failure closes the connection.
    /// </summary>
    public GameLoginStorageTestingRule GameLoginStorage { get; init; } = GameLoginStorageTestingRule.Close;

    /// <summary>The text after a player's name in 03:0F (<see cref="OriginSuffixTestingRule"/>); fixed: ".DH" and the server id.</summary>
    public OriginSuffixTestingRule OriginSuffix { get; init; } = OriginSuffixTestingRule.Fixed;

    /// <summary>
    /// The nine client settings bytes of a character (<see cref="DisplaySettingsTestingRule"/>); nameOnly: 03:01 forces Name only and task
    /// 27 is refused.
    /// </summary>
    public DisplaySettingsTestingRule DisplaySettings { get; init; } = DisplaySettingsTestingRule.NameOnly;

    /// <summary>
    /// What a town say, shout and tell (0501, 0504, 0506) become (<see cref="TownChatTestingRule"/>); echo: 0504 to the speaker and the
    /// scene.
    /// </summary>
    public TownChatTestingRule TownChat { get; init; } = TownChatTestingRule.Echo;

    /// <summary>
    /// What another player's 030C becomes for the others of its Generic scene (<see cref="PeerStopsTestingRule"/>); walk: 680E with speed
    /// 0.
    /// </summary>
    public PeerStopsTestingRule PeerStops { get; init; } = PeerStopsTestingRule.Walk;

    /// <summary>
    /// Whether another player's animal reaches the others of its Generic scene (<see cref="PeerCompanionsTestingRule"/>); off: it does not.
    /// </summary>
    public PeerCompanionsTestingRule PeerCompanions { get; init; } = PeerCompanionsTestingRule.Off;

    /// <summary>
    /// Whether the others of a Generic scene see a player ride its animal (<see cref="PeerMountsTestingRule"/>); off: they are not told.
    /// </summary>
    public PeerMountsTestingRule PeerMounts { get; init; } = PeerMountsTestingRule.Off;

    /// <summary>The speed field of the 682E that mounts a player (<see cref="MountSpeedTestingRule"/>); run: 84, the run speed.</summary>
    public MountSpeedTestingRule MountSpeed { get; init; } = MountSpeedTestingRule.Run;

    /// <summary>How many packets a second one connection may have served (<see cref="PacketBudgetTestingRule"/>); none: no limit.</summary>
    public PacketBudgetTestingRule PacketBudget { get; init; } = PacketBudgetTestingRule.None;

    /// <summary>
    /// What the Game server writes for a request no handler knows (<see cref="UnknownOpcodesTestingRule"/>); probeLog: the whole body,
    /// before the login too.
    /// </summary>
    public UnknownOpcodesTestingRule UnknownOpcodes { get; init; } = UnknownOpcodesTestingRule.ProbeLog;

    public GamePacketLogTestingRule GamePacketLog { get; init; } = GamePacketLogTestingRule.All;

    /// <summary>How many per-packet lines one connection may write a minute (<see cref="LogBudgetTestingRule"/>); none: no limit.</summary>
    public LogBudgetTestingRule LogBudget { get; init; } = LogBudgetTestingRule.None;

    /// <summary>What a port's accept loop does after a failed accept (<see cref="AcceptErrorsTestingRule"/>); stop: it ends.</summary>
    public AcceptErrorsTestingRule AcceptErrors { get; init; } = AcceptErrorsTestingRule.Stop;

    /// <summary>What the log keeps of an exception no code caught (<see cref="LastChanceTestingRule"/>); none: no handler.</summary>
    public LastChanceTestingRule LastChance { get; init; } = LastChanceTestingRule.None;

    /// <summary>
    /// Whether the server sends sd_notify READY/WATCHDOG/STOPPING (<see cref="SystemdWatchdogTestingRule"/>); off: nothing.
    /// </summary>
    public SystemdWatchdogTestingRule SystemdWatchdog { get; init; } = SystemdWatchdogTestingRule.Off;

    /// <summary>Whether the server writes status.json every 10 s (<see cref="StatusFileTestingRule"/>); off: nothing.</summary>
    public StatusFileTestingRule StatusFile { get; init; } = StatusFileTestingRule.Off;

    /// <summary>
    /// The status file's path under <see cref="StatusFileTestingRule.Write"/>; empty: $STATE_DIRECTORY/status.json, else
    /// %LOCALAPPDATA%\Legacy.
    /// </summary>
    public string StatusFilePath { get; init; } = "";

    /// <summary>
    /// Whether the start names the configuration keys the server does not read (<see cref="ConfigCheckTestingRule"/>); silent: no.
    /// </summary>
    public ConfigCheckTestingRule ConfigCheck { get; init; } = ConfigCheckTestingRule.Silent;

    /// <summary>
    /// How many pushes a Battle connection's queue may hold (<see cref="BattleOutboxTestingRule"/>); unbounded: no limit.
    /// </summary>
    public BattleOutboxTestingRule BattleOutbox { get; init; } = BattleOutboxTestingRule.Unbounded;

    /// <summary>How the server keeps what the players change (<see cref="PersistenceTestingRule"/>); none: the storage itself.</summary>
    public PersistenceTestingRule Persistence { get; init; } = PersistenceTestingRule.None;

    /// <summary>The directory of the result journal (<see cref="PersistenceTestingRule.Journal"/>); empty: the default place.</summary>
    public string PersistenceJournal { get; init; } = "";

    /// <summary>
    /// Where the Arena, Confront and Mock battles run (<see cref="BattleProcessTestingRule"/>); inProcess: in this process.
    /// </summary>
    public BattleProcessTestingRule BattleProcess { get; init; } = BattleProcessTestingRule.InProcess;

    /// <summary>The Battle process and its link (<see cref="BattleProcessLinkOptions"/>), read only under battleProcess separate.</summary>
    public BattleProcessLinkOptions BattleProcessLink { get; init; } = new();

    /// <summary>
    /// Which addresses the Battle process's public port serves (<see cref="BattlePortAdmissionTestingRule"/>); open: every one.
    /// </summary>
    public BattlePortAdmissionTestingRule BattlePortAdmission { get; init; } = BattlePortAdmissionTestingRule.Open;

    /// <summary>
    /// A deadline on the unauthenticated phase of a connection (<see cref="PreAuthDeadlineTestingRule"/>); off: a connection keeps its
    /// service's own lifetime.
    /// </summary>
    public PreAuthDeadlineTestingRule PreAuthDeadline { get; init; } = PreAuthDeadlineTestingRule.Off;

    /// <summary>The seconds of preAuthDeadline (<see cref="PreAuthDeadlineOptions"/>), read only under on.</summary>
    public PreAuthDeadlineOptions PreAuthDeadlineValues { get; init; } = new();

    /// <summary>
    /// A cap on how many connections of one port may be unauthenticated at once (<see cref="PreAuthCapTestingRule"/>); off: the port's own
    /// limit only.
    /// </summary>
    public PreAuthCapTestingRule PreAuthCap { get; init; } = PreAuthCapTestingRule.Off;

    /// <summary>The number of preAuthCap (<see cref="PreAuthCapOptions"/>), read only under on.</summary>
    public PreAuthCapOptions PreAuthCapValues { get; init; } = new();

    /// <summary>
    /// How many connections one address may hold on one port (<see cref="ConnectionLimitsTestingRule"/>); none: no limit.
    /// </summary>
    public ConnectionLimitsTestingRule ConnectionLimits { get; init; } = ConnectionLimitsTestingRule.None;

    /// <summary>The numbers of connectionLimits (<see cref="ConnectionLimitOptions"/>), read only under perAddress.</summary>
    public ConnectionLimitOptions ConnectionLimitValues { get; init; } = new();

    /// <summary>
    /// How fast one address may open new connections, over every port of the process (<see cref="ConnectionRatesTestingRule"/>); off: no
    /// rate.
    /// </summary>
    public ConnectionRatesTestingRule ConnectionRates { get; init; } = ConnectionRatesTestingRule.Off;

    /// <summary>The numbers of connectionRates (<see cref="ConnectionRateOptions"/>), read only under perAddress.</summary>
    public ConnectionRateOptions ConnectionRateValues { get; init; } = new();

    /// <summary>
    /// How often an address and an account name may send the account login 01:01 (<see cref="LoginLimitsTestingRule"/>); none: no limit.
    /// </summary>
    public LoginLimitsTestingRule LoginLimits { get; init; } = LoginLimitsTestingRule.None;

    /// <summary>The numbers of loginLimits (<see cref="LoginLimitOptions"/>), read only under perAddress.</summary>
    public LoginLimitOptions LoginLimitValues { get; init; } = new();

    /// <summary>
    /// Whether the Login server accepts only an updated client (<see cref="ClientBuildTestingRule"/>); any: every version.
    /// </summary>
    public ClientBuildTestingRule ClientBuild { get; init; } = ClientBuildTestingRule.Any;

    /// <summary>
    /// What a ban does to an account already in (<see cref="BanEnforcementTestingRule"/>); off: its next account login reads it.
    /// </summary>
    public BanEnforcementTestingRule BanEnforcement { get; init; } = BanEnforcementTestingRule.Off;

    /// <summary>The numbers of banEnforcement (<see cref="BanEnforcementOptions"/>), read only under sweep.</summary>
    public BanEnforcementOptions BanEnforcementValues { get; init; } = new();

    /// <summary>
    /// What a new password must be and how many refused account logins a name takes a day (<see cref="PasswordPolicyTestingRule"/>); off:
    /// any password that is not empty, no daily limit.
    /// </summary>
    public PasswordPolicyTestingRule PasswordPolicy { get; init; } = PasswordPolicyTestingRule.Off;

    /// <summary>The numbers of passwordPolicy (<see cref="PasswordPolicyOptions"/>), read only under enforce.</summary>
    public PasswordPolicyOptions PasswordPolicyValues { get; init; } = new();

    /// <summary>Where the Campaign battles run (<see cref="BattleProcessPveTestingRule"/>); inProcess: in this process.</summary>
    public BattleProcessPveTestingRule BattleProcessPve { get; init; } = BattleProcessPveTestingRule.InProcess;

    /// <summary>
    /// A Campaign selection by a character of neither side (<see cref="CampaignSpectatorsTestingRule"/>); admit: it enters the War Council.
    /// </summary>
    public CampaignSpectatorsTestingRule CampaignSpectators { get; init; } = CampaignSpectatorsTestingRule.Admit;

    /// <summary>The House's Masters Loom; off: no furniture is given.</summary>
    public LoomFurnitureTestingRule LoomFurniture { get; init; } = LoomFurnitureTestingRule.Off;

    /// <summary>The House Loom's Add Element on gear; off: a Loom opens nothing.</summary>
    public LoomTestingRule Loom { get; init; } = LoomTestingRule.Off;

    /// <summary>The Loom's gear element in a PvP battle; off: the built-in elements only.</summary>
    public GearElementTestingRule GearElement { get; init; } = GearElementTestingRule.Off;

    /// <summary>The Merchant's dyes; off: no shop sells a dye.</summary>
    public LoomDyesTestingRule LoomDyes { get; init; } = LoomDyesTestingRule.Off;

    /// <summary>The Loom's colours of the worn gear on the character; off: colour 0.</summary>
    public GearColoursTestingRule GearColours { get; init; } = GearColoursTestingRule.Off;

    /// <summary>The order of the House Loom Dye's list; firstPage: Add Element's rows.</summary>
    public LoomDyeListTestingRule LoomDyeList { get; init; } = LoomDyeListTestingRule.FirstPage;

    /// <summary>The worn gear's element resistance in a Campaign battle; off: wire 57..71 of the Campaign record stay 0.</summary>
    public CampaignGearResistTestingRule CampaignGearResist { get; init; } = CampaignGearResistTestingRule.Off;

    /// <summary>The map of a Campaign battle (<see cref="CampaignMapsTestingRule"/>); fixed: one for each battlefield.</summary>
    public CampaignMapsTestingRule CampaignMaps { get; init; } = CampaignMapsTestingRule.Fixed;

    /// <summary>The damage of the hits in a Campaign battle; flat: 400 of the player, 120 of an NPC.</summary>
    public CampaignDamageTestingRule CampaignDamage { get; init; } = CampaignDamageTestingRule.Flat;

    /// <summary>The House Loom's Sew; off: a placed loom's menu is Dye and Add Element.</summary>
    public LoomSewTestingRule LoomSew { get; init; } = LoomSewTestingRule.Off;

    /// <summary>
    /// The Forces the War Council and a Campaign front's room carry to the client (<see cref="CampaignForcesTestingRule"/>); world: the
    /// World Selection Forces.
    /// </summary>
    public CampaignForcesTestingRule CampaignForces { get; init; } = CampaignForcesTestingRule.World;

    /// <summary>
    /// How long a Campaign battle's pending Results wait (<see cref="CampaignResultsTestingRule"/>); latest: until the next Results login.
    /// </summary>
    public CampaignResultsTestingRule CampaignResults { get; init; } = CampaignResultsTestingRule.Latest;

    /// <summary>
    /// A shorter time limit, in seconds, of the Campaign battles the Battle process builds (their 02:06 world section and their own
    /// deadline).
    /// </summary>
    public int CampaignTimeLimit { get; init; }

    /// <summary>
    /// Whether the town keeps the address of every account login for 30 days (<see cref="LoginIpHistoryTestingRule"/>); off: nothing.
    /// </summary>
    public LoginIpHistoryTestingRule LoginIpHistory { get; init; } = LoginIpHistoryTestingRule.Off;

    /// <summary>
    /// Whether each process writes online.json beside its status.json every 10 s (<see cref="OnlineFileTestingRule"/>); off: nothing.
    /// </summary>
    public OnlineFileTestingRule OnlineFile { get; init; } = OnlineFileTestingRule.Off;

    public ControlChannelTestingRule ControlChannel { get; init; } = ControlChannelTestingRule.Off;

    /// <summary>
    /// A character's progression kept beside it (<see cref="ProgressionTestingRule"/>); off: no progress record is read or written.
    /// </summary>
    public ProgressionTestingRule Progression { get; init; } = ProgressionTestingRule.Off;

    /// <summary>
    /// The labels of World Selection's Force step under retail with scenario 10 (<see cref="ForceLabelsTestingRule"/>); rulers: the 02:03
    /// reply of before.
    /// </summary>
    public ForceLabelsTestingRule ForceLabels { get; init; } = ForceLabelsTestingRule.Rulers;

    /// <summary>The chat lines of Battle Preparations (<see cref="RoomChatTestingRule"/>); off: swallowed.</summary>
    public RoomChatTestingRule RoomChat { get; init; } = RoomChatTestingRule.Off;

    /// <summary>The menu on another player and the Friends class (<see cref="FriendsTestingRule"/>); off.</summary>
    public FriendsTestingRule Friends { get; init; } = FriendsTestingRule.Off;

    /// <summary>The block list under testing.friends retail (<see cref="FriendBlocksTestingRule"/>); off: no block can be made.</summary>
    public FriendBlocksTestingRule FriendBlocks { get; init; } = FriendBlocksTestingRule.Off;

    /// <summary>The party of up to four players (<see cref="PartyTestingRule"/>); off: no party.</summary>
    public PartyTestingRule Party { get; init; } = PartyTestingRule.Off;

    /// <summary>The visit of a friend's House from the Quarters door (<see cref="HouseVisitTestingRule"/>); off.</summary>
    public HouseVisitTestingRule HouseVisit { get; init; } = HouseVisitTestingRule.Off;

    /// <summary>The emotes of a town, 0502 and 030E (<see cref="EmotesTestingRule"/>); off: swallowed.</summary>
    public EmotesTestingRule Emotes { get; init; } = EmotesTestingRule.Off;

    /// <summary>The other players' places on every client's overview map (<see cref="PlayerMapTestingRule"/>); off: no event 9.</summary>
    public PlayerMapTestingRule PlayerMap { get; init; } = PlayerMapTestingRule.Off;

    /// <summary>A tell to a character away in a battle (<see cref="BattleTellTestingRule"/>); off: 6A08 kind 1.</summary>
    public BattleTellTestingRule BattleTell { get; init; } = BattleTellTestingRule.Off;

    /// <summary>The packet of a tell for the character it is for (<see cref="TellSoundTestingRule"/>); off: 6A08.</summary>
    public TellSoundTestingRule TellSound { get; init; } = TellSoundTestingRule.Off;

    /// <summary>
    /// How fast one connection may send town chat and how many shouts a Generic scene relays (<see cref="ChatRatesTestingRule"/>); off: no
    /// limit of its own.
    /// </summary>
    public ChatRatesTestingRule ChatRates { get; init; } = ChatRatesTestingRule.Off;

    /// <summary>The numbers of chatRates (<see cref="ChatRateOptions"/>), read only under perConnection.</summary>
    public ChatRateOptions ChatRateValues { get; init; } = new();

    /// <summary>
    /// Whether a log line's control characters are escaped before it is written (<see cref="LogEscapeTestingRule"/>); off: written as
    /// given.
    /// </summary>
    public LogEscapeTestingRule LogEscape { get; init; } = LogEscapeTestingRule.Off;

    /// <summary>
    /// How many warning lines of one kind the log takes a second (<see cref="LogLineBudgetTestingRule"/>); off: every one.
    /// </summary>
    public LogLineBudgetTestingRule LogLineBudget { get; init; } = LogLineBudgetTestingRule.Off;

    /// <summary>
    /// The Communal Forge and the Communal Loom of the Markets (<see cref="CommunalTestingRule"/>); off: a click on one gets its bare 0A10.
    /// </summary>
    public CommunalTestingRule Communal { get; init; } = CommunalTestingRule.Off;

    /// <summary>The rows of the other players on a battle's loading screen (<see cref="LoadingRowsTestingRule"/>); off: no 64:05.</summary>
    public LoadingRowsTestingRule LoadingRows { get; init; } = LoadingRowsTestingRule.Off;

    /// <summary>
    /// The lieutenants' skills that need the server's events (<see cref="LieutenantBuffsTestingRule"/>); off: they change nothing.
    /// </summary>
    public LieutenantBuffsTestingRule LieutenantBuffs { get; init; } = LieutenantBuffsTestingRule.Off;

    /// <summary>
    /// The armor of a lieutenant by its master's Lieutenant upgrade (<see cref="LieutenantArmorTestingRule"/>); off: the client's own 0.
    /// </summary>
    public LieutenantArmorTestingRule LieutenantArmor { get; init; } = LieutenantArmorTestingRule.Off;

    /// <summary>The guild (<see cref="GuildTestingRule"/>); off: no guild.</summary>
    public GuildTestingRule Guild { get; init; } = GuildTestingRule.Off;

    /// <summary>Create Guild at a general (<see cref="GuildCreationTestingRule"/>); off: refused.</summary>
    public GuildCreationTestingRule GuildCreation { get; init; } = GuildCreationTestingRule.Off;

    /// <summary>The guild's name on a member's body (<see cref="GuildNamesTestingRule"/>); off: none.</summary>
    public GuildNamesTestingRule GuildNames { get; init; } = GuildNamesTestingRule.Off;

    /// <summary>
    /// The pages of Main Commands, Situation and the Force rows (<see cref="MainCommandsTestingRule"/>); off: result 0 and no window.
    /// </summary>
    public MainCommandsTestingRule MainCommands { get; init; } = MainCommandsTestingRule.Off;

    /// <summary>The Recipe page of Main Commands (<see cref="CookingTestingRule"/>); off: refused.</summary>
    public CookingTestingRule Cooking { get; init; } = CookingTestingRule.Off;

    /// <summary>Status on another player, row 53 and 0313 (<see cref="PlayerStatusTestingRule"/>); off: no row.</summary>
    public PlayerStatusTestingRule PlayerStatus { get; init; } = PlayerStatusTestingRule.Off;

    /// <summary>
    /// The Communication Settings window, 0322 and 0323 (<see cref="CommunicationSettingsTestingRule"/>); off: 0322 answered empty.
    /// </summary>
    public CommunicationSettingsTestingRule CommunicationSettings { get; init; } = CommunicationSettingsTestingRule.Off;

    /// <summary>
    /// Sharing and View of the Friend List, 040A and 040D (<see cref="FriendSharingTestingRule"/>); off: refused and not open.
    /// </summary>
    public FriendSharingTestingRule FriendSharing { get; init; } = FriendSharingTestingRule.Off;

    /// <summary>
    /// Force to leave in Battle Preparations and Back from the Marshal's room list (<see cref="RoomCommandsTestingRule"/>); off: 0812
    /// swallowed and a second 1201 refused.
    /// </summary>
    public RoomCommandsTestingRule RoomCommands { get; init; } = RoomCommandsTestingRule.Off;
}
