using Legacy.Server.Configuration;
using Legacy.Server.Battle;
using Legacy.Server.Battle.Split;
using Legacy.Server.Diagnostics;
using Legacy.Server.Game;
using Legacy.Server.Persistence;
using System.Net;

namespace Legacy.Server.Runtime;

/// <summary>
/// The process-wide rules and catalogs of a server, set once at the start from the configuration, in the order the start lines show them.
/// </summary>
public static class ServerStatics
{
    public static StaticsSnapshot Apply(ServerOptions options, ServerRole role, ClientGearCatalog gear, ClientWeaponCatalog weapons,
        IGameRepository? repository, BattleHandoffRegistry battleHandoffs, IPAddress advertisedGameAddress)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!Enum.IsDefined(role))
            throw new ArgumentOutOfRangeException(nameof(role));
        // The town refuses a battleProcess it cannot run with before any rule is set and before the storage write below (the testing
        // arsenal's copies).
        if (role == ServerRole.Game && options.Testing.BattleProcess != BattleProcessTestingRule.InProcess)
            BattleProcessRules.Validate(options, role, BattleProcess.TownConfigPath());
        if (options.Testing.Progression != ProgressionTestingRule.Off || ProgressionRules.Retail) ProgressionRules.Apply(options, role);
        ArgumentNullException.ThrowIfNull(gear);
        ArgumentNullException.ThrowIfNull(weapons);
        ArgumentNullException.ThrowIfNull(battleHandoffs);
        ArgumentNullException.ThrowIfNull(advertisedGameAddress);
        options = Effective(options, role);
        if (role == ServerRole.Battle)
            repository = null;
        GameLoginStorage.UseStorage(repository);
        BattleMusouCatalog.Load(options.ClientRoot);
        BattleMusouPower.Load(options.ClientRoot);
        BattleMoveElements.Load(options.ClientRoot);
        if (options.Testing.Burn != BurnTestingRule.Off) BattleHitStun.Load(options.ClientRoot);
        if (options.Testing.BurnPaths != BurnPathsTestingRule.Off) BattleHitFire.Load(options.ClientRoot);
        BattleItemElements.Load(options.ClientRoot);
        BattleSpecialItems.Load(options.ClientRoot);
        ArenaBattleProtocol.Load(options.ClientRoot);
        BattleSceneObjects.Load(options.ClientRoot);
        if (options.Testing.Boundaries == BoundaryTestingRule.Capture) BattleBoundaries.Load(options.ClientRoot);
        BattleBaseStructures.Load(options.ClientRoot);
        // testing.progression retail: the towers of the Courtyard battles with tower bases (171), one log line each
        // (Battle/Scenario/CourtyardTowers.cs).
        if (ProgressionRules.Retail) Battle.Scenario.CourtyardTowers.Load(options.ClientRoot);
        ArenaProtocol.UseCatalogs(weapons, gear);
        var loans = WeaponLoanPolicy.Build(weapons, options.Testing.Weapons, WeaponLoanPolicy.PlayableInBattle);
        ArenaProtocol.UseWeaponLoans(loans);
        var arsenal = WeaponArsenal.Build(weapons, loans, options.Testing.Arsenal);
        if (options.Testing.ArsenalRank != ArsenalRankTestingRule.Mixed) TestingArsenal.Use(arsenal = WeaponArsenal.Build(weapons, loans, options.Testing.Arsenal, options.Testing.ArsenalRank)); else
        TestingArsenal.Use(arsenal);
        if (loans.IsOff || arsenal.IsOff)
            ConsoleLog.Info($"Weapon testing: loans {(loans.IsOff ? "off" : "on")}, arsenal {(arsenal.IsOff ? "off" : "on")} " +
                $"(testing.weapons = {options.Testing.Weapons}, testing.arsenal = [{string.Join(", ", options.Testing.Arsenal)}], " +
                $"weapon catalog {(weapons.IsEmpty ? "EMPTY: check clientRoot" : "loaded")}); with both off every character has only " +
                "its own weapons. Turn them on with \"testing\": { \"weapons\": \"playableWithCorruption\", \"arsenal\": [ \"*\" ] }.");
        if (repository is ITestingArsenalRepository copies)
            foreach (var change in copies.ReleaseArsenalCopies((character, catalogId) => arsenal.Applies(character) && loans.Allows(catalogId)))
                ConsoleLog.Info($"Testing arsenal released: {change}.");
        BattleWeaponStats.Load(options.ClientRoot);
        if (options.Testing.Loom != LoomTestingRule.Off) LoomRules.Load(options.ClientRoot);
        // testing.progression retail: the NPC stat rows for the First Battle's hits as well, and their start line
        // (TutorialMissionRuntime.RetailDamage.cs).
        if (ProgressionRules.Retail) { NpcStatTable.Load(options.ClientRoot); ConsoleLog.Info(TutorialRetailDamage.StartLine()); } else
        // testing.campaignDamage retail reads the same rows for the hits of a Campaign battle (Battle/CampaignDamage.cs).
        if (options.Testing.NpcStats == NpcStatsTestingRule.Retail || options.Testing.CampaignDamage == CampaignDamageTestingRule.Retail) NpcStatTable.Load(options.ClientRoot);
        if (options.Testing.Loom == LoomTestingRule.ElementDye) LoomDyeRules.Load(options.ClientRoot);
        if (options.Testing.LoomSew != LoomSewTestingRule.Off && options.Testing.Loom == LoomTestingRule.ElementDye) LoomSewRules.Load(options.ClientRoot);
        if (options.Testing.GearColours != GearColoursTestingRule.Off) GearColours.Warm(repository);
        // testing.cooking recipes: the client's recipes, before the start line that names what they lack.
        if (options.Testing.Cooking != CookingTestingRule.Off) CookingRules.Load(options.ClientRoot);
        GearStats.Load(options.ClientRoot);
        ArenaProtocol.UseGearRule(options.Testing.GearStats);
        // Only the town chooses the profile at launch.
        if (role == ServerRole.Game)
            GearSets.Configure(options, gear);
        ArenaMatch.UseServerItemRule(options.Testing.ServerItems);
        PreparationItemLoans.Use(options.Testing.ItemLoans);
        ConsoleLog.Info(PreparationItemLoans.Describe());
        PreparationHiddenItems.Use(options.Testing.HiddenItems);
        if (PreparationHiddenItems.Active) ConsoleLog.Info(PreparationHiddenItems.StartLine());
        ArenaMatch.UseLieutenantRule(options.Testing.Lieutenants);
        ConsoleLog.Info($"Lieutenants: {options.Testing.Lieutenants} (" + (options.Testing.Lieutenants == LieutenantTestingRule.Off
            ? "none" : options.Testing.Lieutenants == LieutenantTestingRule.Appear ? "Melee Confront: the client's generic lieutenant beside every player, driven by its master's client, no damage yet" : "Melee Confront: the generic lieutenant beside every player; it deals and takes hits (server Life 1200 shown as 140), falls, scores a K.O. for the player who fells it, and comes back beside its master 15 s later") + ").");
        LieutenantCatalog.Use(options.Testing.LieutenantChoice, options.Testing.Lieutenants);
        ArenaMatch.UseDisconnectRule(options.Testing.Disconnects);
        ConsoleLog.Info($"Disconnects: {options.Testing.Disconnects} (" + (options.Testing.Disconnects == DisconnectTestingRule.Stand
            ? "a player who leaves becomes the client's COM (event 25), stays and can be K.O.'d; the battle goes on while a player is connected"
            : "a team with no player left loses at once") + ").");
        ArenaMatch.UseNpcSlotRule(options.Testing.NpcSlots);
        ConsoleLog.Info($"NPC slots: {options.Testing.NpcSlots} (" + (options.Testing.NpcSlots == NpcSlotTestingRule.Clear
            ? "event 33 for every role of a streamed group before its event 29, so no event 29 lands on a record the client still holds"
            : "event 29 alone") + ").");
        ArenaMatch.UseCaptureFallRule(options.Testing.CaptureFall);
        ConsoleLog.Info($"Capture fall: {options.Testing.CaptureFall} (" + (options.Testing.CaptureFall == CaptureFallTestingRule.Fall
            ? "a captured base's old garrison falls on every client, event 37 with 0 and event 7, no drop, no K.O.; event 33 clears each record 3 s later"
            : "a captured base's old garrison vanishes with event 33") + ").");
        ArenaMatch.UsePushArmingRule(options.Testing.PushArming);
        ConsoleLog.Info($"Push arming: {options.Testing.PushArming} (" + (options.Testing.PushArming == PushArmingTestingRule.Report ? "a seat's pushes wait from its population until its first report, which sends them in order; one line per arming" : "pushes go out at once") + ").");
        ArenaMatch.UseBattleLogRule(options.Testing.BattleLog);
        ConsoleLog.Info($"Battle log: {options.Testing.BattleLog} (" + (options.Testing.BattleLog == BattleLogTestingRule.Split ? "a lieutenant's fall, an NPC it fells and lines with a player always, its other NPC lines capped at 150, call lines in local time, the hit phase every 30 s; these lines after the match lock" : "unchanged") + "); lieutenant Life shown: humans 140, House animals 111.");
        LieutenantBlock.UseGateRule(options.Testing.LieutenantGate);
        ConsoleLog.Info($"Lieutenant gate: {options.Testing.LieutenantGate} (" + (options.Testing.LieutenantGate == LieutenantGateTestingRule.Confront ? "the House animals are offered and sent only in a Melee Confront off map 20" : "the House animals in every room") + ").");
        ArenaMatch.UseLieutenantKillRule(options.Testing.LieutenantKills);
        ConsoleLog.Info($"Lieutenant kills: {options.Testing.LieutenantKills} (" + (options.Testing.LieutenantKills == LieutenantKillTestingRule.Drops ? "an NPC felled by a lieutenant drops what a player's kill drops" + (options.Testing.Lieutenants == LieutenantTestingRule.Fight ? "" : "; no effect: the lieutenants do not fight") : "an NPC felled by a lieutenant drops nothing") + ").");
        ArenaMatch.UseTimeOutJudgmentRule(options.Testing.TimeOutJudgment);
        if (LobbyJudgment.StartLine(options.Testing.TimeOutJudgment) is { } lobbyJudgment) ConsoleLog.Info(lobbyJudgment); else
        ConsoleLog.Info($"Time-out judgment: {options.Testing.TimeOutJudgment} (" + (options.Testing.TimeOutJudgment == TimeOutJudgmentTestingRule.Judgment ? "at the time limit the commander scores decide alone; an equal score is a draw, 64:02 code 5" : "at the time limit an equal commander score goes to the teams' K.O.s, codes 14 / 15") + ").");
        ArenaMatch.UseLieutenantPlaceRule(options.Testing.LieutenantPlace);
        ArenaMatch.UseLieutenantCommandRule(options.Testing.LieutenantCommands);
        ConsoleLog.Info($"Lieutenant place: {options.Testing.LieutenantPlace}; lieutenant commands: {options.Testing.LieutenantCommands} " +
            "(call: the key ',' (C2S 5) turns Attack → Capture → Wait with S2C 27 to the master).");
        ConsoleLog.Info($"Lieutenant choice: {LieutenantCatalog.Rule} (" + (LieutenantCatalog.Rule switch
        {
            LieutenantChoiceTestingRule.Catalog =>
                "Battle Preparations lends 1 Officer, 2 Clerk, 3 an Officer with the seat's weapon; the choice goes into the bootstrap record, flag 8",
            LieutenantChoiceTestingRule.House =>
                "Battle Preparations lends 1 Officer, 2 Clerk, 3 an Officer with the seat's weapon and the House animals 4..10 " +
                "(Tiger, Wolf, Bear, Panda, Fox, Deer, Elephant, fighting kinds 109..115); the choice goes into the bootstrap record, flag 8",
            _ => "the client's generic lieutenant",
        }) + ").");
        ArenaNpcField.UseStreamingRule(options.Testing.NpcStreaming);
        ConsoleLog.Info($"NPC streaming: {options.Testing.NpcStreaming} (" + (options.Testing.NpcStreaming switch
        {
            NpcStreamingTestingRule.Nearest =>
                $"the garrison of the base a player stands in first, then the nearest groups; a group within {ArenaNpcField.PinRadius} of a " +
                $"player, fighting, or guarding an occupied base stays; the farthest quiet groups give way, at most {ArenaNpcField.EvictionsPerStep} roles a second",
            NpcStreamingTestingRule.Garrison =>
                $"the garrison of the enemy or neutral base a player comes within {ArenaNpcField.ApproachMargin} of is asked before the player " +
                $"enters, key units first (over {ArenaNpcField.CrowdPlayers} players the key units and {ArenaNpcField.CrowdSquads} squads); a group " +
                $"within {ArenaNpcField.GarrisonPinRadius} of a player ({ArenaNpcField.PinRadius} while a garrison asks), fighting, or guarding an " +
                $"occupied base stays; soldier squads give way first, at most {ArenaNpcField.GarrisonEvictionsPerStep} roles a second, every other " +
                $"player keeps {ArenaNpcField.GarrisonFloor}; event 33s go {ArenaNpcField.RetiresPerPacket} to a packet",
            _ => "by the groups' homes, with the role balance",
        }) + ").");
        ArenaNpcField.UseSurvivorRule(options.Testing.TroopSurvivors);
        ArenaNpcField.UseRetireRule(options.Testing.NpcRetire);
        ConsoleLog.Info($"NPC survivors: {options.Testing.TroopSurvivors} (" + (options.Testing.TroopSurvivors ==
            TroopSurvivorTestingRule.Keep ? "a formation whose captain fell waits while a survivor stands, and returns whole " +
            $"{ArenaNpcField.SurvivorGrace.TotalSeconds:0} s after the last one" : "the quiet survivors leave when the formation returns") +
            $"); NPC retirement: {options.Testing.NpcRetire} (" + (options.Testing.NpcRetire == NpcRetireTestingRule.Seen
            ? "a group with a living member within its retirement radius of a player stays" : "by the group's home") + ").");
        ConsoleLog.Info($"Server item effects: {options.Testing.ServerItems} (honor: support items 38/39 × 1.5/× 2; elixir: 45/46 " +
            "⌊L/2⌋+1/+2 Life every 2 s; huaTuo: 44 +50 Life per named enemy; sashes: 30 no wear, 31 +10 durability).");
        ArenaProtocol.UseGearResistRule(options.Testing.GearResist);
        ConsoleLog.Info($"Gear resistance: {options.Testing.GearResist}" + options.Testing.GearResist switch
        {
            GearResistTestingRule.Client => " (the worn pieces' elements in record wire 57..71: the victim's client evades).",
            GearResistTestingRule.Table => " (wire 57..71, and the attacker's element level -1 per resisting piece of the victim).",
            _ => " (no piece resists).",
        });
        GearCloset.Use(options.Testing.GearCloset, gear);
        ConsoleLog.Info($"Gear closet: {options.Testing.GearCloset}" + (options.Testing.GearCloset != GearClosetTestingRule.Rows
            ? $" (the House Wardrobe lists every wearable piece, the pieces with an element first, then the strongest, 89 a page: male " +
              $"{string.Join("/", Enumerable.Range(0, 5).Select(group => GearCloset.CountOf(0, (ClientGearCategory)group)))}, female " +
              $"{string.Join("/", Enumerable.Range(0, 5).Select(group => GearCloset.CountOf(1, (ClientGearCategory)group)))})."
            : " (the Wardrobe's +0 looks)."));
        ConsoleLog.Info($"Gear stats: {options.Testing.GearStats}, {GearStats.Records} pieces, {GearStats.WithElement} with an element " +
            (options.Testing.GearStats == GearStatsTestingRule.Worn
                ? "(the worn pieces' stats in record wire 24..36 and in the server's Life, Musou, Attack, Defense, siege Damage)."
                : "(gear changes only the looks)."));
        ArenaMatch.UseNpcAuthority(options.NpcAuthority);
        ConsoleLog.Info($"NPC authority: broker {options.NpcAuthority.Broker}, seat link line every {options.NpcAuthority.SeatLogSeconds} s.");
        ConsoleLog.Info(options.NpcAuthority.LagLine());
        ArenaMatch.UseDamageRule(options.Testing.Damage);
        ConsoleLog.Info($"PvP damage rule: {options.Testing.Damage}" + (options.Testing.Damage == DamageTestingRule.Formula
            ? $" (weapon stats {(BattleWeaponStats.Loaded ? "loaded" : "missing, flat instead")})." : "."));
        ArenaMatch.UseVorpalRule(options.Testing.Vorpal);
        OfficerLifeBars.Use(options.Testing.OfficerBars);
        ConsoleLog.Info($"Vorpal rule: {options.Testing.Vorpal}" + (options.Testing.Vorpal == VorpalTestingRule.Off
            ? " (element hits are traced only)." : $" (Vorpal Orb minimum {ArenaMatch.VorpalMinimum(1)}, True Vorpal Orb " +
            $"{ArenaMatch.VorpalMinimum(2)}; drain {(options.Testing.Vorpal == VorpalTestingRule.Full ? "the minimum" : "half the minimum")} " +
            "per enemy struck and from a struck player)."));
        ConsoleLog.Info($"Officer Life bars: {options.Testing.OfficerBars}" + (options.Testing.OfficerBars == OfficerBarTestingRule.Short
            ? $" (Confront field officers: client maximum {OfficerLifeBars.ClientLife}, the server's Life sent in proportion)." : "."));
        ArenaProtocol.UseTemperRule(options.Testing.Temper);
        ConsoleLog.Info($"Weapon temper in battle: {options.Testing.Temper}" + (options.Testing.Temper == TemperTestingRule.Off
            ? " (the world's eleven weapon bytes stay zero: every stat position of the flask ring is a timed buffer)."
            : $" (the frozen copy's temper levels are the stat caps; gains from the copy or the catalog, weapon stats " +
              $"{(BattleWeaponStats.Loaded ? "loaded" : "missing")})."));
        ArenaMatch.UseMusouTakenRule(options.Testing.MusouTaken);
        ConsoleLog.Info($"Musou for a hit taken: {options.Testing.MusouTaken}" + (options.Testing.MusouTaken == MusouTakenTestingRule.Power
            ? $" (the attacker's move power per hit, as a hit dealt gives; an NPC's hit power {ArenaMatch.TakenHitPower})." : "."));
        ArenaMatch.UseBaseStatsRule(options.Testing.BaseStats);
        ConsoleLog.Info($"Base stats: {options.Testing.BaseStats}" + (options.Testing.BaseStats == BaseStatsTestingRule.Table
            ? " (Attack / Defense in a base of one's own side by element and tier, a quarter per standing urn)." : "."));
        ArenaMatch.UseNpcBarsRule(options.Testing.NpcBars);
        ConsoleLog.Info($"NPC Life bars: {options.Testing.NpcBars}" + (options.Testing.NpcBars == NpcBarsTestingRule.Proportional
            ? " (Confront: every NPC Life above the client's maximum, the prototype's base Life, is sent in proportion)." : "."));
        ArenaMatch.UseElementDamageRule(options.Testing.ElementDamage);
        ConsoleLog.Info($"Element damage: {options.Testing.ElementDamage}" + (options.Testing.ElementDamage == ElementDamageTestingRule.Table
            ? " (a hit whose element fired x (1 + base x level): Fire 0.175, Ice 0.25, Wind 0.5, Lightning 0.5; Phoenix without an element x 1.25)."
            : "."));
        ArenaMatch.UseSiegeRule(options.Testing.Siege);
        ConsoleLog.Info($"Siege damage: {options.Testing.Siege}" + (options.Testing.Siege == SiegeTestingRule.Formula
            ? " (a hit on an urn or a platform: Damage × (10 + catalog byte 28 + Damage stars) / 60 + 1; Obliterate ×3, Majesty)."
            : $" ({ArenaMatch.StructureDamage} a hit)."));
        WeaponUsageRule.Use(options.Testing.WeaponUsage);
        ConsoleLog.Info($"Weapon usage shown: {options.Testing.WeaponUsage}" + (options.Testing.WeaponUsage == WeaponUsageTestingRule.Full
            ? " (every weapon record carries usage 255: Modify x/5, the Forge's 255 gate passes; the save keeps each copy's own usage)."
            : " (each copy's own usage)."));
        WeaponDurabilityRule.Use(options.Testing.WeaponDurability);
        ArenaMatch.UseBaseElementCaptureRule(options.Testing.BaseElementCapture);
        ArenaMatch.UseKillCreditRules(options.Testing.LieutenantCredit, options.Testing.NpcCredit);
        ArenaMatch.UseFenceRule(options.Testing.Fences);
        ArenaMatch.UseTestRules(options.Testing);
        // testing.mainCommands retail: the first Battle Results picture, read in the background beside the start.
        if (MainCommandPages.On) MainCommandPages.Warm(repository);
        if (options.Testing.ForceLabels != ForceLabelsTestingRule.Rulers || Login.ForceLabels.Rule != ForceLabelsTestingRule.Rulers) Login.ForceLabels.Apply(options, advertisedGameAddress);
        if (role == ServerRole.Game) NewCharacterFurniture.LoadTemplate(options.SceneRoutesPath);
        ConsoleLog.Info($"Fences: {options.Testing.Fences} (" + (options.Testing.Fences == FenceTestingRule.Break ? "a base's fences (kind 16, 40 Life) break under an enemy player's hits, both teams at a fake camp; event 3 then event 46, no drop" : "hits on fences are ignored") + ").");
        ConsoleLog.Info($"Kill credit: lieutenant {options.Testing.LieutenantCredit}, NPC {options.Testing.NpcCredit} (master: a player felled by a lieutenant is its master's commander K.O.; team: a player felled by an NPC of a team is the commander K.O. of that team's nearest player; none: nobody's).");
        ConsoleLog.Info($"Base element at a capture: {options.Testing.BaseElementCapture} (" + (options.Testing.BaseElementCapture == BaseElementCaptureTestingRule.Fixed ? "a base keeps its starting element: event 22 command 31 after every event 6 of a non-supply base" : "the capturer's orb colours the base, the client's own rule") + ").");
        ConsoleLog.Info($"Weapon durability shown: {options.Testing.WeaponDurability} (" + (options.Testing.WeaponDurability == WeaponDurabilityTestingRule.Full ? "every weapon record shows Temper Durability 100, and Elemental Durability 100 with an element; nothing is saved" : "the copy's saved bytes, 0 for every copy") + ").");
        ArenaMatch.UseDropTimingRule(options.Testing.DropTiming);
        ConsoleLog.Info($"NPC drops: {options.Testing.DropTiming}" + (options.Testing.DropTiming == DropTimingTestingRule.Corpse
            ? $" (held until the owner's client removes the corpse, C2S 17, at most {ArenaMatch.DropHoldLimit.TotalSeconds:0.#} s)."
            : " (with the fall)."));
        ArenaMatch.UseFillInRule(options.Testing.FillIns);
        ConsoleLog.Info($"Fill-in AI officers: {options.Testing.FillIns}" + (options.Testing.FillIns switch
        {
            FillInTestingRule.Standing => " (empty Confront seats: event 32 at population, no owner; client default records, no damage).",
            FillInTestingRule.Driven => $" (empty Confront seats: event 32 at population; {FillInOfficers.HandoverDelay.TotalSeconds:0} s later " +
                "event 31+43 to the team's first player, event 30 to the others; client default records, no damage).",
            _ => ".",
        }));
        GarrisonPlaceholders.Use(options.Testing.BaseCommanders);
        ConsoleLog.Info($"Base commanders: {options.Testing.BaseCommanders}" + (options.Testing.BaseCommanders == BaseCommanderTestingRule.None
            ? " (unit 0 of a garrison keeps its object and is never materialized, the client builds it with no members)." : "."));
        ArenaProtocol.UseBattle(battleHandoffs, new BattlePresentation(advertisedGameAddress,
            checked((ushort)options.Battle.Port)));
        return new StaticsSnapshot(role, options, loans, arsenal);
    }

    /// <summary>The options <see cref="Apply"/> runs with: the configuration itself for the town.</summary>
    public static ServerOptions Effective(ServerOptions options, ServerRole role)
    {
        ArgumentNullException.ThrowIfNull(options);
        return role == ServerRole.Battle
            ? options with
            {
                Testing = options.Testing with
                {
                    Persistence = BattleProcessRules.BattlePersistence,
                    BattleAdmission = BattleAdmissionTestingRule.Lease,
                },
            }
            : options;
    }
}

/// <summary>What <see cref="ServerStatics.Apply"/> set: the role, the options it ran with, the weapon loans and the arsenal.</summary>
public sealed record StaticsSnapshot(ServerRole Role, ServerOptions Effective, WeaponLoanPolicy Loans, WeaponArsenal Arsenal);
