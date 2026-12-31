using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    public static void UseTestRules(TestingOptions testing)
    {
        TestingEnumValidation.Validate(testing);
        // The handlers first, so an exception no code catches while the other rules start is in the log too.
        Diagnostics.LastChance.Use(testing.LastChance);
        ConsoleLog.Info($"Test period: {(testing.TestPeriod ? $"on ({TestPeriodPreset.RuleNames.Count} rules take the test period's values unless the configuration names them)" : "off (every rule at its own default unless the configuration names it)")}.");
        UsePersistenceRule(testing.Persistence);
        ConsoleLog.Info(Persistence.Gateway.PersistenceGateway.Describe(PersistenceRule));
        UseMusouMinimumRule(testing.MusouMinimum);
        UseVorpalDamageRule(testing.VorpalDamage);
        UseVorpalLevelsRule(testing.VorpalLevels);
        ConsoleLog.Info(VorpalLevelsStartLine(testing.VorpalLevels));
        ArenaNpcField.UseShareRule(testing.TroopShare);
        ConsoleLog.Info(ArenaNpcField.ShareStartLine(testing.TroopShare, testing.NpcStreaming));
        ArenaNpcField.UseTroopMeterRule(testing.TroopMeter);
        BattleBaseElements.UseSupplyRule(testing.SupplyElement);
        UseCounterElementRule(testing.CounterElement);
        UseNpcHitRule(testing.NpcHit);
        ConsoleLog.Info(NpcHitStartLine(testing.NpcHit));
        UseNpcStatsRule(testing.NpcStats);
        ConsoleLog.Info(NpcStatsStartLine(testing.NpcStats, testing.Damage, testing.OfficerBars));
        UseNpcRecoveryRule(testing.NpcRecovery);
        UseSupplyDropRule(testing.SupplyDrop);
        UseOfficerDropRule(testing.OfficerDrop);
        UseCaptainDropRule(testing.CaptainDrop);
        UseLieutenantDropRule(testing.LieutenantDrop);
        BattleBaseElements.UseTypesRule(testing.BaseTypes);
        BattleBaseElements.UseElementsRule(testing.BaseElements);
        UseReviveDelayRule(testing.ReviveDelay);
        UseEndSettleRule(testing.EndSettle);
        UseWithdrawTimingRule(testing.WithdrawTiming);
        UseLuckRule(testing.Luck);
        ConsoleLog.Info(LuckStartLine(testing.Luck));
        UseCrateRule(testing.Crates);
        SeatWire.Use(testing.NpcViews);
        ConsoleLog.Info(SeatWire.StartLine(testing.NpcViews));
        UseHitAuditRule(testing.HitAudit);
        ConsoleLog.Info(HitAuditStartLine(testing.HitAudit));
        UseMatchClockRule(testing.MatchClock);
        Diagnostics.QueuedConsoleSink.Use(testing.LogSink);
        Diagnostics.PacketLog.Use(testing.PacketLog);
        Transport.BattleWrites.Use(testing.BattleWrites);
        ConsoleLog.Info($"Latency: log sink {testing.LogSink}, packet log {testing.PacketLog}, battle writes {testing.BattleWrites} (" +
            (testing.LogSink == LogSinkTestingRule.Queued ? "log lines go to a queue a dedicated thread writes" : "log lines are written under the console lock") +
            (testing.PacketLog == PacketLogTestingRule.Quiet ? "; no line per class-0x65 report" : "") +
            (testing.BattleWrites == BattleWritesTestingRule.Coalesced ? "; one socket write per wake" : "; one socket write per packet") + ").");
        if (testing.RuntimeProbe == RuntimeProbeTestingRule.Log)
            ConsoleLog.Info($"Runtime probe: {testing.RuntimeProbe} (every {RuntimeProbe.DefaultInterval.TotalMilliseconds:0} ms a " +
                "dedicated thread queues one thread-pool item and sends one byte over a loopback TCP pair, and times both waits; " +
                $"every {RuntimeProbe.DefaultWindow.TotalSeconds:0} s one \"Runtime probe 10s:\" line with the dispatch and io waits, " +
                "the pool, lock contention, GC collections and pauses (in-process runtime events), CPU and dropped log lines).");
        RuntimeProbe.Use(testing.RuntimeProbe);
        if (testing.SystemdWatchdog != SystemdWatchdogTestingRule.Off || testing.StatusFile != StatusFileTestingRule.Off ||
            testing.ConfigCheck != ConfigCheckTestingRule.Silent)
            ConsoleLog.Info($"Operations: systemd watchdog {testing.SystemdWatchdog}, status file {testing.StatusFile}, " +
                $"configuration check {testing.ConfigCheck} (notify: READY=1 once the four ports listen, WATCHDOG=1 while they " +
                "listen and the thread pool runs, STOPPING=1 at the stop; write: status.json every 10 s" +
                "; warn: the keys no setting reads).");
        if (Split.BattleRoleOps.Active) Split.BattleRoleOps.UseConfigCheck(testing.ConfigCheck); else
        ConfigKeyCheck.Use(testing.ConfigCheck);
        if (Split.BattleRoleOps.Active) Split.BattleRoleOps.UseSystemd(testing.SystemdWatchdog); else
        Runtime.SystemdNotify.Use(testing.SystemdWatchdog);
        if (Split.BattleRoleOps.Active) Split.BattleRoleOps.UseStatusFile(testing.StatusFile, testing.StatusFilePath); else
        Runtime.StatusFile.Use(testing.StatusFile, testing.StatusFilePath);
        if (testing.LockProbe == LockProbeTestingRule.Log)
            ConsoleLog.Info($"Lock probe: {testing.LockProbe} ({LockProbe.Describe()}).");
        LockProbe.Use(testing.LockProbe);
        WeaponArsenalRank.Use(testing.ArsenalRank);
        ConsoleLog.Info(WeaponArsenalRank.StartLine(testing.ArsenalRank));
        Game.CharacterStatus.Use(testing.CharacterStatus);
        ConsoleLog.Info(Game.CharacterStatus.StartLine(testing.CharacterStatus));
        Game.TownForceTable.Use(testing.TownForceTable);
        ConsoleLog.Info(Game.TownForceTable.StartLine(testing.TownForceTable));
        Game.ItemStacks.Use(testing.ItemStacks);
        if (testing.Progression == ProgressionTestingRule.Retail) ConsoleLog.Info(Game.Scenario.RetailSheet.ItemStacksStartLine(testing.ItemStacks)); else
        ConsoleLog.Info(Game.ItemStacks.StartLine(testing.ItemStacks));
        if (testing.CharacterStatus != CharacterStatusTestingRule.None) ConsoleLog.Info(Game.CharacterStatusRows.StartLine(testing.CharacterStatus));
        Game.BlacksmithSpecialGain.Use(testing.SpecialGain, testing.Temper);
        ConsoleLog.Info(Game.BlacksmithSpecialGain.StartLine(testing.SpecialGain, testing.Temper));
        WeaponBasicStats.Use(testing.WeaponBasic);
        ConsoleLog.Info(WeaponBasicStats.StartLine(testing.WeaponBasic));
        WeaponTemperFill.Use(testing.TemperFill);
        ConsoleLog.Info(WeaponTemperFill.StartLine(testing.TemperFill, testing.Temper));
        Game.CityBlacksmith.Use(testing.Blacksmith);
        if (testing.Progression == ProgressionTestingRule.Retail) ConsoleLog.Info(Game.Scenario.RetailBlacksmith.StartLine(testing.Blacksmith)); else
        ConsoleLog.Info($"Blacksmith: {testing.Blacksmith} (" + (testing.Blacksmith.HasFlag(BlacksmithTestingRule.Temper)
            ? "Temper lists the saved copies and raises one stat for the client's price and L+1 gems" +
              (testing.Blacksmith.HasFlag(BlacksmithTestingRule.Specials) ? ", with special upgrades (15/226)" : "")
            : "every Blacksmith row is refused") + ").");
        if (testing.Progression == ProgressionTestingRule.Retail) ConsoleLog.Info(Game.BlacksmithRepair.StartLine(Game.Scenario.RetailBlacksmith.Services, testing.BlacksmithCost)); else
        ConsoleLog.Info(Game.BlacksmithRepair.StartLine(testing.Blacksmith, testing.BlacksmithCost));
        Game.BlacksmithModifyValues.Use(testing.ModifyValues);
        if (testing.Progression == ProgressionTestingRule.Retail) ConsoleLog.Info(Game.BlacksmithModifyValues.StartLine(Game.Scenario.RetailBlacksmith.ModifyValues, Game.Scenario.RetailBlacksmith.Services)); else
        ConsoleLog.Info(Game.BlacksmithModifyValues.StartLine(testing.ModifyValues, testing.Blacksmith));
        Game.BlacksmithEmblemPoints.Use(testing.EmblemPoints);
        ConsoleLog.Info(Game.BlacksmithEmblemPoints.StartLine(testing.EmblemPoints, testing.Blacksmith));
        Persistence.TestWalletPolicy.Use(testing.TestWallet);
        if (testing.Progression == ProgressionTestingRule.Retail) ConsoleLog.Info(Game.Scenario.RetailSheet.WalletStartLine(testing.TestWallet)); else
        ConsoleLog.Info(Persistence.TestWalletPolicy.StartLine(testing.TestWallet));
        Game.OreSupply.Use(testing.Ores);
        ConsoleLog.Info(Game.OreSupply.StartLine(testing.Ores, testing.Forge, testing.Grinding, testing.Blacksmith, testing.Loom));
        Game.LoomScrollSupply.Use(testing.LoomScrolls);
        ConsoleLog.Info(Game.LoomScrollSupply.StartLine(testing.LoomScrolls, testing.Loom));
        Game.BlacksmithSpecialChance.Use(testing.SpecialChance, testing.Blacksmith);
        if (testing.Progression == ProgressionTestingRule.Retail) ConsoleLog.Info(Game.BlacksmithSpecialChance.StartLine(testing.SpecialChance, Game.Scenario.RetailBlacksmith.Services)); else
        ConsoleLog.Info(Game.BlacksmithSpecialChance.StartLine(testing.SpecialChance, testing.Blacksmith));
        Game.BlacksmithGrinding.Use(testing.Grinding);
        ConsoleLog.Info(Game.BlacksmithGrinding.StartLine(testing.Grinding, testing.BlacksmithCost));
        if (testing.Progression == ProgressionTestingRule.Retail) ConsoleLog.Info(Game.BlacksmithModify.StartLine(Game.Scenario.RetailBlacksmith.Services, testing.BlacksmithCost)); else
        ConsoleLog.Info(Game.BlacksmithModify.StartLine(testing.Blacksmith, testing.BlacksmithCost));
        if (testing.Progression == ProgressionTestingRule.Retail) ConsoleLog.Info(Game.BlacksmithRemove.StartLine(Game.Scenario.RetailBlacksmith.Services, testing.BlacksmithCost)); else
        ConsoleLog.Info(Game.BlacksmithRemove.StartLine(testing.Blacksmith, testing.BlacksmithCost));
        if (testing.Blacksmith.HasFlag(BlacksmithTestingRule.Activate)) ConsoleLog.Info(Game.Scenario.RetailActivate.StartLine);
        Game.BlacksmithCost.Use(testing.BlacksmithCost);
        if (testing.Progression == ProgressionTestingRule.Retail) ConsoleLog.Info(Game.BlacksmithCost.StartLine(testing.BlacksmithCost, Game.Scenario.RetailBlacksmith.Services)); else
        ConsoleLog.Info(Game.BlacksmithCost.StartLine(testing.BlacksmithCost, testing.Blacksmith));
        Game.CharacterInfoRecord.Use(testing.CharacterInfo);
        ConsoleLog.Info(Game.CharacterInfoRecord.StartLine(testing.CharacterInfo));
        Game.CampaignRoomPreparation.Use(testing.CampaignPreparation);
        ConsoleLog.Info(Game.CampaignRoomPreparation.StartLine(testing.CampaignPreparation));
        Game.CampaignForces.Use(testing.CampaignForces);
        ConsoleLog.Info(Game.CampaignForces.StartLine(testing.CampaignForces));
        ConsoleLog.Info($"Battle clock: {testing.MatchClock} (" + (testing.MatchClock == MatchClockTestingRule.Resilient
            ? $"a failed tick is logged and the clock goes on; after {MaximumClockFaults} in a row the battle stops and frees its seats"
            : testing.MatchClock == MatchClockTestingRule.ResilientFinish
                ? $"a failed tick is logged and the clock goes on; after {MaximumClockFaults} in a row the battle is finished (judged as at the " +
                  "time limit, 64:02 and the Results to every connected seat), then its clock stops"
                : "a failed tick stops the clock for good") + ").");
        UseBattleTickRule(testing.BattleTick);
        ConsoleLog.Info(BattleTickStartLine());
        ReturnLeasePolicy.Use(testing.ReturnLease);
        ConsoleLog.Info($"Return leases: {testing.ReturnLease} (" + testing.ReturnLease switch
        {
            ReturnLeaseTestingRule.ResultsOverHouse => "a battle's Results lease replaces the House lease left by the previous Arena/Confront Results exit",
            ReturnLeaseTestingRule.NewestWins => "a battle's Results lease replaces the House lease of the previous Results exit and the unconsumed " +
                "Results lease of an older battle (a client closed on the Results screen)",
            _ => "a live lease refuses any new one; a match ending within a minute of the last Results exit has no Results",
        } + ").");
        Game.PacketHooks.UseClickMenus(testing.ClickMenus);
        ConsoleLog.Info($"Furniture menus: {testing.ClickMenus} (" + (testing.ClickMenus == ClickMenuTestingRule.CloseOnReady
            ? "68:19 closes a Desk/Wardrobe/Armory/Bookshelf menu the server still counts as open; Main Commands answer again"
            : "an opened furniture menu counts as open until the next scene; some Main Commands tasks stay unanswered meanwhile") + ").");
        Game.HouseForge.Use(testing.Forge);
        ConsoleLog.Info(Game.HouseForge.StartLine(testing.Forge));
        Game.HouseForgeFurniture.Use(testing.ForgeFurniture);
        ConsoleLog.Info(Game.HouseForgeFurniture.StartLine(testing.ForgeFurniture));
        UseWeaponElementRule(testing.WeaponElement);
        ConsoleLog.Info(WeaponElementStartLine(testing.WeaponElement));
        Game.DuplicateLogins.Use(testing.DuplicateLogin);
        ConsoleLog.Info($"Duplicate logins: {testing.DuplicateLogin} (" + (testing.DuplicateLogin == DuplicateLoginTestingRule.ReplaceOld
            ? "a character's new Game login closes its older Game connections, as a login from another place; until they are gone neither session is shown the other's body"
            : "a character may hold several Game connections at once; each shows its own body in the town") + ").");
        Transport.GameConnectionLifetime.Use(testing.GameLifetime);
        ConsoleLog.Info($"Game connection lifetime: {testing.GameLifetime} (" + (testing.GameLifetime == GameLifetimeTestingRule.Idle
            ? $"closed after {Transport.GameConnectionLifetime.IdleWindow.TotalSeconds:0} s without a packet; the client's heartbeat comes every 30 s"
            : $"cut {Transport.GameConnectionLifetime.Cap.TotalHours:0} h after the connect, whatever the client does") + ").");
        Transport.LoginLink.Use(testing.LoginLink);
        ConsoleLog.Info($"Login connection lifetime: {testing.LoginLink} (" + (testing.LoginLink == LoginLinkTestingRule.Idle
            ? $"closed after {Transport.LoginLink.Window.TotalSeconds:0} s without a read, counted from the connect; the client's 04:01 comes every 30 s"
            : $"cut {Transport.LoginLink.Fixed.TotalMinutes:0} min after the connect, whatever the client does; the line says retired") + ").");
        Transport.BattleLink.Use(testing.BattleLink);
        ConsoleLog.Info($"Battle connection lifetime: {testing.BattleLink} (" + (testing.BattleLink == BattleLinkTestingRule.Idle
            ? $"closed after {Transport.BattleLink.Window.TotalSeconds:0} s without a read, counted from the connect; a scheduled update is not a read"
            : "no limit; a silent Battle connection lives until the client closes it or the server retires it") + ").");
        SourceRetirement.Use(testing.SourceRetire);
        ConsoleLog.Info($"Source Game retirement: {testing.SourceRetire} (" + (testing.SourceRetire == SourceRetireTestingRule.Detached
            ? "one second after the bootstrap answer, beside the Battle read loop, which goes on reading; a Battle socket closed within the second still retires it, only a service stop ends the wait"
            : "the Battle read loop waits one second after the bootstrap answer and reads nothing meanwhile") + ").");
        BattleRetireClose.Use(testing.BattleRetireClose);
        ConsoleLog.Info($"Battle retire close: {testing.BattleRetireClose} (" + (testing.BattleRetireClose == BattleRetireCloseTestingRule.Guarded
            ? "the close a second after the Results login finds a Battle connection the client already closed, counts it and writes one INFO line"
            : "the close a second after the Results login cancels the Battle connection; one the client already closed faults the close's task") + ").");
        Game.MarketPanelPolicy.Use(testing.MarketPanels);
        ConsoleLog.Info($"Market panels: {testing.MarketPanels} (" + (testing.MarketPanels == MarketPanelTestingRule.SwallowLast
            ? "an open panel keeps only the requests no other handler answers; Log Out and the menus' requests are answered"
            : "an open panel swallows every request outside the known opcodes, Log Out included") + ").");
        Game.PeerRecords.Use(testing.PeerRecords);
        ConsoleLog.Info($"Peer records: {testing.PeerRecords} (" + (testing.PeerRecords != PeerRecordsTestingRule.Direct
            ? $"another player's 03:0F/03:10/03:30 and the Arena room's 6D03 read the character from the PostgreSQL read model ({Persistence.CharacterRecordCache.DefaultCapacity} characters, {Persistence.CharacterRecordCache.DefaultMaxAge.TotalSeconds:0} s at most, a version every write raises); JSON storage reads it unchanged"
            : "one storage read per record request, on the requesting connection") + ").");
        if (testing.PeerRecords == PeerRecordsTestingRule.CachedWarm)
            ConsoleLog.Info($"Peer records warm: a dedicated thread reads again a character whose write raised its version and one read in the last " +
                $"{Persistence.CharacterRecordWarmer.KeepWarm.TotalMinutes:0} min whose entry is {Persistence.CharacterRecordWarmer.Margin.TotalSeconds:0} s " +
                $"from its age limit (scan every {Persistence.CharacterRecordWarmer.ScanPeriod.TotalSeconds:0} s, at most " +
                $"{Persistence.CharacterRecordWarmer.QueueCapacity} queued, one read at a time), under the same version check; the answers are the same bytes. " +
                "Every read model of the process is warmed: PostgreSQL's own and, under persistence cache, the persistence layer's (over JSON too); " +
                $"a slot read within that span stays past the idle sweep; a failed warm read pauses the warm reads for {Persistence.CharacterRecordWarmer.FailurePause.TotalSeconds:0} s; " +
                "the thread ends when the rule leaves cachedWarm.");
        Game.ArenaRoomRegistry.UseRoomLeave(testing.RoomLeave);
        ConsoleLog.Info($"Room departures: {testing.RoomLeave} (" + (testing.RoomLeave == RoomLeaveTestingRule.Push
            ? $"a member whose connection closed, or who went into another room, leaves at once: a counting-down room waits again and every {Game.ArenaRoomSweeper.Period.TotalSeconds:0} s the others get 6D03 and 6D04 waiting"
            : "a closed connection's member stays in its room until the room is next read, nobody is told; a member gone into another room leaves a countdown running") + ").");
        Game.ArenaRoomRegistry.UseRoomPages(testing.RoomPages);
        ConsoleLog.Info($"Room pages: {testing.RoomPages} (" + (testing.RoomPages == RoomPagesTestingRule.Indexed
            ? "one prune per 0807/0809/1201/1C02 with the connection checks outside the room lock, the page's rooms under one lock, its records from the storage unchanged; the room scene finds its member by an index"
            : "every room read prunes under the room lock (19 times for an 0809 page), asking the scene presence per member; the room scene scans every room") + ").");
        Game.ArenaProtocol.UseStrayPages(testing.StrayRoomPages);
        ConsoleLog.Info($"Stray room pages: {testing.StrayRoomPages} (" + (testing.StrayRoomPages == StrayRoomPagesTestingRule.EmptyPage
            ? "an 0809 with no room list open is answered with result 0 and no rooms, which wakes the client's task"
            : "an 0809 with no room list open goes where unknown requests go (the lieutenant handler swallows it; the client's task waits 90 s and ends)") + ").");
        Game.CampaignSpectators.Use(testing.CampaignSpectators);
        ConsoleLog.Info(Game.CampaignSpectators.StartLine(testing.CampaignSpectators));
        Game.TownFixes.Use(testing.TownFixes);
        ConsoleLog.Info($"Town fixes: {testing.TownFixes} (" + (testing.TownFixes == TownFixesTestingRule.MarshalQuest
            ? "the Marshal's Quest row opens the Quest panel as the other NPCs' rows do"
            : "the Marshal's Quest row is refused (0A0B -1)") + ").");
        WeaponEmblems.Use(testing.WeaponEmblems);
        ConsoleLog.Info(WeaponEmblems.StartLine(testing.WeaponEmblems));
        Persistence.ArsenalTemperPolicy.Use(testing.ArsenalTemper);
        ConsoleLog.Info($"Arsenal Temper: {testing.ArsenalTemper} (" + (testing.ArsenalTemper == ArsenalTemperTestingRule.Keep
            ? $"a tempered arsenal copy becomes the character's own weapon in the Temper's save, so later arsenal equips keep it; with {ClientWeaponCatalog.ArmoryStorageCapacity} or more weapons held the Temper of the arsenal copy is refused and nothing is charged; permanent: going back to lost, leaving the arsenal or narrowing the weapons does not return a kept copy, and a kept unreleased one makes the Broker under releasedOnly and Blacksmith Lock 322 (and, without the arsenal, the retail Armory and Main Commands Weapons) refuse that character"
            : "a tempered arsenal copy stays the arsenal copy; the next arsenal equip of another weapon drops it with its Temper") + ").");
        Game.TestingArsenal.UseOwnedOnly(testing.ArsenalOwnedOnly);
        if (testing.ArsenalOwnedOnly)
            ConsoleLog.Info("Arsenal owned-only: Armory, Weapons and Battle Preparations list stored copies only; the Blacksmith's stock and saved weapons are unchanged.");
        Game.ArmorySlots.Use(testing.ArmorySlots);
        ConsoleLog.Info(Game.ArmorySlots.StartLine(testing.ArmorySlots));
        Game.WeaponShop.Use(testing.WeaponShop);
        ConsoleLog.Info(Game.WeaponShop.StartLine(testing.WeaponShop));
        Game.BrokerWeaponListing.Use(testing.BrokerWeapons);
        ConsoleLog.Info($"Broker List Weapons: {testing.BrokerWeapons} (" + (testing.BrokerWeapons == BrokerWeaponsTestingRule.EveryCopy
            ? $"every saved copy, the equipped one first, an unreleased catalog row with its row; a copy with no row, invalid bytes or a repeated id, and any after {ClientWeaponCatalog.ArmoryStorageCapacity}, is left out and logged"
            : "a copy of an unreleased catalog row, a repeated id or more than 4 copies refuses the whole panel (0A0B -1)") + ").");
        Game.GamePushQueue.Use(testing.GamePushes);
        ConsoleLog.Info($"Game pushes: {testing.GamePushes} (" + (testing.GamePushes == GamePushesTestingRule.Ordered
            ? $"one FIFO per Game connection, written in the order the pushes are decided, one drain per wave; above {Game.GamePushQueue.DefaultSoftItems} queued a body's new 680E replaces its older one; above {Game.GamePushQueue.DefaultHardItems} pushes or {Game.GamePushQueue.DefaultHardBytes / 1024} KiB, or {Game.GamePushQueue.StallLimit.TotalSeconds:0} s without a write while pushes wait, the connection is a slow consumer: its pushes are dropped and counted and its Game connection is closed; a body's 680F/680E/6810 decided before its recipient changed scene is not written"
            : "one pool task per push and recipient; a connection's socket takes them in whichever order the tasks reach its send gate") + ").");
        Game.ArenaProtocol.UseRoomPushes(testing.RoomPushes, testing.GamePushes);
        ConsoleLog.Info($"Room pushes: {testing.RoomPushes} (" + (testing.RoomPushes == RoomPushesTestingRule.Serialized
            ? $"a room's 6D03/6D04 are built from one reading of its members, Ready, phase and generation and put on each player's queue under the room's own lock, each member's character read once before it ({Game.ArenaProtocol.RoomPushAttempts} tries when a player comes in between); the timer follows the phase; a push decided before a newer countdown sends its 6D03 but not its 6D04; a Battle Preparations weapon change takes the same lock; a Ready clicker whose 080A reply is older than the room gets a fresh 6D04"
            : "each recipient's 6D03/6D04 is built when its turn comes, with the timer the caller chose, every member's character read again for every recipient; a Battle Preparations weapon change is pushed on its own") + ").");
        Game.PeerInterest.Use(testing.SceneEntry);
        ConsoleLog.Info($"Scene entry: {testing.SceneEntry} (" + (Game.PeerInterest.Active
            ? $"a town scene's 030A list and its registration are reconciled: the entering connection's pushes wait for its 030A (at most {Game.GamePushQueue.HoldLimit.TotalSeconds:0} s), then 680F for the bodies its list missed and 6810 for the announced ones already gone; before a body push is written, each body it names is brought to where it is (held in the connection's scene, not held elsewhere), so no 680F of a held body, no 680E before its 680F and no 6810 of a body not held is written"
            : testing.SceneEntry == SceneEntryTestingRule.Reconcile
                ? "reconcile needs gamePushes: ordered; as legacy: the 030A list and the registration are read apart and pushes may reach the socket before the 030A"
                : "the 030A list and the registration are read apart; a body entering or leaving between them is missed or stays, and pushes may reach the socket before the 030A") + ").");
        Transport.PacketFaults.Use(testing.FaultContainment);
        ConsoleLog.Info($"Fault containment of packets: {testing.FaultContainment} (" + (testing.FaultContainment == FaultContainmentTestingRule.Contain
            ? "an exception of a Game or Battle handler leaves that packet unanswered and the connection open, one line at most a second per " +
              $"connection and a summary every {Transport.PacketFaults.Window.TotalSeconds:0} s; still closing: before the login (Game 01:01 kept), " +
              "the scene changes 00:01/03:01/03:0A/0B:10/0B:11/13:01, Battle packets other than class 0x65, 7F:01 and 05:01, an Arena seat's " +
              "class-0x65 report, unread bytes left, cancellation, disposal and memory; " +
              $"{Transport.PacketFaults.QuarantineFaults} faults of one opcode in {Transport.PacketFaults.Window.TotalSeconds:0} s drop that " +
              $"opcode for {Transport.PacketFaults.Window.TotalSeconds:0} s (class-0x65 reports are never dropped), the {Transport.PacketFaults.Budget + 1}th fault closes the connection"
            : "an exception of a Game or Battle handler closes that connection") + ").");
        Transport.PacketFaults.UseStorage(testing.StorageFaults);
        ConsoleLog.Info($"Storage faults at the packet boundary: {testing.StorageFaults} (" + (testing.FaultContainment != FaultContainmentTestingRule.Contain
            ? "unused: faultContainment is off, a storage failure closes the connection"
            : testing.StorageFaults == StorageFaultsTestingRule.Exempt
                ? "a storage failure leaves its packet unanswered without counting toward the budget or the quarantine; no number of them closes the connection"
                : "a storage failure counts toward the budget and the quarantine like any other fault") + ").");
        UseFaultContainment(testing.FaultContainment);
        Transport.BattleWrites.UseFaults(testing.FaultContainment);
        Game.GamePushQueue.UseFaults(testing.FaultContainment);
        Game.PeerRecords.UseFaults(testing.FaultContainment);
        ConsoleLog.Info($"Fault containment of battles and writers: {testing.FaultContainment} (" + (testing.FaultContainment == FaultContainmentTestingRule.Contain
            ? "an exception inside a match lock ends that battle at once, judged as at the time limit, with 64:02 and the Results for every " +
              "connected seat (a seat still loading gets them at its first report in the battle) and its records written; a fault in the " +
              "end itself still sends 64:02 and the Results by a shorter end; a records " +
              "write that throws leaves the receipt on stderr and the packets go; a Battle writer skips a batch that throws (checked before its " +
              $"first encryption) and the {Transport.BattleWrites.FaultsToClose}rd within {Transport.BattleWrites.FaultWindow.TotalSeconds:0} s " +
              "closes that connection alone; a Game push drain whose scene check throws writes the push unchecked; a peer record the storage " +
              "cannot read is answered from its last good read (as a missing one if it was never read) and not read again for " +
              $"{Game.PeerRecords.FailureMemory.TotalSeconds:0} s; one error " +
              "or warning line per fault, within a budget"
            : "an exception inside a match lock leaves the battle half changed and its packets unsent; a Battle writer that throws stops " +
              "for good; a Game push drain whose scene check throws stops; a peer record the storage cannot read closes the asking connection") + ").");
        ArenaBattleChannel.UseOutbox(testing.BattleOutbox);
        ConsoleLog.Info($"Battle outbox: {testing.BattleOutbox} (" + (testing.BattleOutbox == BattleOutboxTestingRule.Bounded
            ? $"a Battle connection's push queue holds {ArenaBattleChannel.OutboxLimit} batches at most; a push that finds it full closes that " +
              "connection alone, its seat leaves the battle as at a lost connection"
            : "a Battle connection's push queue has no limit; a client that stops reading keeps the battle's pushes in memory") + ").");
        BattleAdmissionPolicy.Use(testing.BattleAdmission);
        ConsoleLog.Info($"Battle admission: {testing.BattleAdmission} (" + (testing.BattleAdmission == BattleAdmissionTestingRule.Lease
            ? "the Battle probe 00:01 takes the owner from its launch lease, no storage read"
            : "the Battle probe 00:01 takes its lease, then reads the owner from the storage; a failed read closes the connection") + ").");
        Game.GameAdmissionPolicy.Use(testing.GameAdmission);
        ConsoleLog.Info($"Game admission: {testing.GameAdmission} (" + (testing.GameAdmission == GameAdmissionTestingRule.Lease
            ? "the Game login 00:01 takes the owner from its Login ticket or return lease, no storage read"
            : "the Game login 00:01 takes its ticket or return lease, then reads the owner from the storage; a failed read closes the connection") + ").");
        Login.LoginStoragePolicy.Use(testing.LoginStorage);
        ConsoleLog.Info($"Login storage failures: {testing.LoginStorage} (" + (testing.LoginStorage == LoginStorageTestingRule.Refuse
            ? $"a failed storage at 01:01 answers {Login.LoginStoragePolicy.NotResponding} (\"the server is not responding, try again\"), at 03:01 -1 " +
              "(\"unable to execute, try again\"); 02:07 and 02:01 still close the Login connection"
            : "a failed storage at any Login request closes the Login connection") + ").");
        Login.ServerListKeys.Use(testing.ServerListKeys);
        ConsoleLog.Info(Login.ServerListKeys.StartLine());
        Login.CreationKey.Use(testing.CreationKey);
        ConsoleLog.Info(Login.CreationKey.StartLine());
        Login.CharacterSlots.Use(testing.CharacterSlots);
        ConsoleLog.Info(Login.CharacterSlots.StartLine());
        Game.GameLoginStorage.Use(testing.GameLoginStorage, testing.Persistence);
        ConsoleLog.Info($"Game login storage failures: {testing.GameLoginStorage} (" + (testing.GameLoginStorage == GameLoginStorageTestingRule.Wait
            ? "a Game scene change (00:01, 03:01, 03:0A, 0B:10, 0B:11, 13:01) runs its handler after one storage read of the character " +
              $"succeeds; while it fails the packet waits, without a thread and without the send gate, every " +
              $"{Game.GameLoginStorage.Poll.TotalMilliseconds:0} ms one waiting packet reads again, at most " +
              $"{Game.GameLoginStorage.Deadline.TotalSeconds:0} s from its arrival and {Game.GameLoginStorage.WaiterLimit} connections at once, " +
              $"{Game.GameLoginStorage.ReleasePerPoll} let go a poll once the storage answers (needs persistence failFast); " +
              "past either the handler runs at once and a storage failure in it closes the connection"
            : "a storage failure in a Game scene change closes the connection") + ").");
        Game.PreAuthScene.Use(testing.PreAuthScene);
        ConsoleLog.Info(Game.PreAuthScene.StartLine(testing.PreAuthScene));
        Game.OriginSuffix.Use(testing.OriginSuffix);
        ConsoleLog.Info($"Origin suffix: {testing.OriginSuffix} (" + (testing.OriginSuffix == OriginSuffixTestingRule.Origin
            ? $"a player's 03:0F name ends in the client's own text for the character's origin (text 0x{Game.OriginSuffix.TextHandle:X} + origin, " +
              $"{Game.OriginSuffix.Origins.Count()} origins: 26 {Game.OriginSuffix.TextFor(26)}, 35 {Game.OriginSuffix.TextFor(35)}); an origin " +
              "the client has no text for keeps .DH and the server id; the origin field identity[1..2] stays 0"
            : "a player's 03:0F name ends in .DH and the server id (at least 1), whatever the origin") + ").");
        Login.SameName.Use(testing.SameName);
        ConsoleLog.Info(Login.SameName.StartLine());
        Login.CharacterNames.Use(testing.CharacterNames);
        ConsoleLog.Info(Login.CharacterNames.StartLine());
        Login.CreationValidation.Use(testing.CreationValidation);
        ConsoleLog.Info(Login.CreationValidation.StartLine());
        Game.HouseLoomFurniture.Use(testing.LoomFurniture);
        ConsoleLog.Info(Game.HouseLoomFurniture.StartLine(testing.LoomFurniture));
        Game.HouseLoom.Use(testing.Loom);
        ConsoleLog.Info(Game.HouseLoom.StartLine(testing.Loom));
        Game.GearCrafts.Use(testing.GearElement);
        ConsoleLog.Info(Game.GearCrafts.StartLine(testing.GearElement, testing.GearResist));
        ConsoleLog.Info(Game.HouseLoomDye.StartLine(testing.Loom));
        Game.LoomDyes.Use(testing.LoomDyes);
        ConsoleLog.Info(Game.LoomDyes.StartLine(testing.LoomDyes));
        Game.GearColours.Use(testing.GearColours);
        ConsoleLog.Info(Game.GearColours.StartLine(testing.GearColours));
        Game.LoomDyeList.Use(testing.LoomDyeList);
        ConsoleLog.Info(Game.LoomDyeList.StartLine(testing.LoomDyeList, testing.Loom));
        BattleGearColours.Use(testing.GearColours);
        ConsoleLog.Info(BattleGearColours.StartLine(testing.GearColours));
        CampaignGearResist.Use(testing.CampaignGearResist);
        ConsoleLog.Info(CampaignGearResist.StartLine(testing.CampaignGearResist, testing.GearResist, testing.GearElement));
        CampaignDamage.Use(testing.CampaignDamage);
        CampaignDamage.Announce();
        Game.HouseLoomSew.Use(testing.LoomSew);
        ConsoleLog.Info(Game.HouseLoomSew.StartLine(testing.LoomSew, testing.Loom));
        Game.TownChat.Use(testing.TownChat);
        ConsoleLog.Info(Game.TownChat.StartLine());
        Game.PeerStops.Use(testing.PeerStops);
        ConsoleLog.Info(Game.PeerStops.StartLine());
        Game.PeerCompanions.Use(testing.PeerCompanions);
        ConsoleLog.Info(Game.PeerCompanions.StartLine());
        Game.PeerMounts.Use(testing.PeerMounts);
        ConsoleLog.Info(Game.PeerMounts.StartLine());
        Transport.PacketBudget.Use(testing.PacketBudget);
        ConsoleLog.Info($"Packet budget: {testing.PacketBudget} (" + (testing.PacketBudget == PacketBudgetTestingRule.Throttle
            ? $"a token bucket per connection: Game {Transport.PacketBudget.GameRate}/s with a burst of {Transport.PacketBudget.GameBurst}, " +
              $"Battle {Transport.PacketBudget.BattleRate}/s with {Transport.PacketBudget.BattleBurst}, Login {Transport.PacketBudget.LoginRate}/s " +
              $"with {Transport.PacketBudget.LoginBurst}; a Game packet after the login other than a scene change, a Battle class-0x65 " +
              "report and a Battle 7F:01 over it are dropped unanswered and counted; a scene change after the login and any other Battle " +
              $"packet draw on a reserve of their own ({Transport.PacketBudget.ReserveRate}/s with {Transport.PacketBudget.ReserveBurst}) and " +
              "close that connection past it; a Game packet before the login or a Login request over the bucket closes that connection, as " +
              $"do more than {Transport.PacketBudget.HardFactor}x its rate within the last {Transport.PacketBudget.HardWindow.TotalSeconds:0} s; " +
              $"a packet weighs one more for every {Transport.PacketBudget.WeightBytes} bytes; one line at most every " +
              $"{Transport.PacketBudget.WarnInterval.TotalSeconds:0} s per connection, a summary every {Transport.PacketBudget.SummaryPeriod.TotalSeconds:0} s"
            : "no limit: every packet a connection sends reaches its handler") + ").");
        Diagnostics.PacketLog.UseUnknown(testing.UnknownOpcodes);
        Diagnostics.PacketLog.UseGame(testing.GamePacketLog);
        Diagnostics.PacketLog.UseBudget(testing.LogBudget);
        ConsoleLog.Info($"Packet lines: unknown opcodes {testing.UnknownOpcodes}, game packet log {testing.GamePacketLog}, log budget " +
            $"{testing.LogBudget} (" + (testing.UnknownOpcodes == UnknownOpcodesTestingRule.Bounded
                ? $"a Game request no handler knows closes the connection before the login and after it is one warning with at most " +
                  $"{Diagnostics.PacketLog.UnknownBytes} bytes in hex, {Diagnostics.PacketLog.UnknownLinesPerMinute} a minute per connection" +
                  (testing.MarketPanels == MarketPanelTestingRule.SwallowLast
                      ? ", an open Market panel's unknown request too"
                      : "; an open Market panel's unknown request keeps its own line under marketPanels swallowFirst") +
                  " (unanswered only while the lieutenant handler swallows unknown requests, its default; with its swallow knob at 0 " +
                  "every request no handler knows closes its connection under either value)"
                : "a Game request no handler knows is unanswered before the login too, with its whole body in hex on the console") +
            (testing.GamePacketLog == GamePacketLogTestingRule.Quiet
                ? "; no Game line for 01:01, 03:0C, 03:0D, 03:0F, 03:10, 03:11, 03:30 and 08:09 (counted)"
                : "; one Game line per packet") +
            (testing.LogBudget == LogBudgetTestingRule.PerConnection
                ? $"; at most {Diagnostics.PacketLog.LinesPerMinute} per-packet Game or Battle lines a minute per connection for its " +
                  "frequent packets (the eight above, class-0x65 reports) and as many for the others (the rest counted)"
                : "; no per-connection line limit") +
            (testing.UnknownOpcodes != UnknownOpcodesTestingRule.ProbeLog || testing.GamePacketLog != GamePacketLogTestingRule.All ||
             testing.LogBudget != LogBudgetTestingRule.None
                ? $"; a summary every {Diagnostics.PacketLog.Window.TotalSeconds:0} s" : "") + ").");
        Transport.AcceptHandoff.Use(testing.AcceptHandoff);
        ConsoleLog.Info($"Accept handoff: {testing.AcceptHandoff} (" + testing.AcceptHandoff switch
        {
            AcceptHandoffTestingRule.Pool => "each port's accept loop hands a new connection to the thread pool before its line, ModPow and hello " +
                "and accepts the next one at once; 01:01 runs its PBKDF2 on the Login read loop",
            AcceptHandoffTestingRule.PoolLoginWorkers => "each port's accept loop hands a new connection to the thread pool before its line, ModPow " +
                $"and hello; 01:01 account logins run on {Transport.AccountLoginWorkers.WorkerCount} dedicated threads " +
                $"(at most {Transport.AccountLoginWorkers.QueueCapacity} admitted), off the thread pool",
            _ => "a new connection's line, ModPow and hello run on its port's accept loop before the next accept; " +
                "01:01 runs its PBKDF2 on the Login read loop",
        } + ").");
        Transport.AcceptErrors.Use(testing.AcceptErrors);
        ConsoleLog.Info($"Accept errors: {testing.AcceptErrors} (" + (testing.AcceptErrors == AcceptErrorsTestingRule.Continue
            ? $"a failed accept is one line (at most one a second per port), a wait of {Transport.AcceptErrors.FirstWait.TotalMilliseconds:0} ms " +
              $"doubling to {Transport.AcceptErrors.LongestWait.TotalSeconds:0} s ({Transport.AcceptErrors.ResourceWait.TotalMilliseconds:0} ms at first " +
              "out of sockets or buffers) and the port accepts again; a listener that is gone ends the port's loop with an error line"
            : "the first failed accept that is not the server's stop ends that port's accept loop without a line; the port accepts nothing more") + ").");
        Transport.BattlePortAdmission.Use(testing.BattlePortAdmission, testing.AcceptErrors, testing.BattleProcess, testing.BattleProcessPve);
        ConsoleLog.Info(Transport.BattlePortAdmission.StartLine());
        Transport.PreAuthDeadline.Use(testing.PreAuthDeadline, testing.PreAuthDeadlineValues);
        ConsoleLog.Info(Transport.PreAuthDeadline.StartLine());
        Transport.PreAuthDeadline.UseCap(testing.PreAuthCap, testing.PreAuthCapValues);
        ConsoleLog.Info(Transport.PreAuthDeadline.CapStartLine());
        Transport.ConnectionLimits.Use(testing.ConnectionLimits, testing.ConnectionLimitValues);
        ConsoleLog.Info(Transport.ConnectionLimits.StartLine());
        Transport.ConnectionRateLimiter.Use(testing.ConnectionRates, testing.ConnectionRateValues);
        ConsoleLog.Info(Transport.ConnectionRateLimiter.StartLine());
        Login.LoginLimits.Use(testing.LoginLimits, testing.LoginLimitValues);
        ConsoleLog.Info(Login.LoginLimits.StartLine());
        Game.BanEnforcement.Use(testing.BanEnforcement, testing.BanEnforcementValues);
        ConsoleLog.Info(Game.BanEnforcement.StartLine());
        Login.PasswordPolicy.Use(testing.PasswordPolicy, testing.PasswordPolicyValues);
        ConsoleLog.Info(Login.PasswordPolicy.StartLine());
        Split.PveRules.Use(testing);
        ConsoleLog.Info(Split.PveRules.StartLine());
        ArenaNpcField.UseGarrisonLogRule(testing.GarrisonLog);
        ConsoleLog.Info(ArenaNpcField.GarrisonLogStartLine(testing.GarrisonLog, testing.NpcStreaming));
        ArenaNpcField.UseAskRule(testing.NpcAsk);
        // The npcAsk line names the quarantine of testing.roleQuarantine, so that rule is set first (its own line is below).
        ArenaNpcField.UseRoleQuarantineRule(testing.RoleQuarantine);
        ConsoleLineEdit.Edit = ArenaNpcField.ReturnLineEdit(testing.TroopRespawn);
        ConsoleLog.Info(ArenaNpcField.AskStartLine(testing.NpcAsk, testing.NpcStreaming));
        ArenaNpcField.UseReturnRule(testing.TroopReturn);
        ConsoleLog.Info(ArenaNpcField.ReturnStartLine(testing.TroopReturn, testing.NpcStreaming));
        Diagnostics.LastChance.Use(testing.LastChance);
        ConsoleLineEdit.Edit = null;
        ConsoleLog.Info($"Last chance: {testing.LastChance} (" + (testing.LastChance == LastChanceTestingRule.Log
            ? "an exception no code caught is one error line with its thread and stack, drained before the process ends; a faulted task " +
              "nobody awaited is one warning a second at most; a timer's failed log line and the log writer's failures are counted " +
              "and go to the standard error"
            : "no handler: an exception no code caught reaches only the standard error, a faulted task nobody awaited leaves no line") + ").");
        ArenaNpcField.UseSpawnRule(testing.TroopSpawn);
        ConsoleLog.Info(ArenaNpcField.SpawnStartLine(testing.TroopSpawn, testing.NpcStreaming));
        ArenaNpcField.UseSurvivorHoldRule(testing.SurvivorHold);
        ConsoleLineEdit.Edit = ArenaNpcField.HoldLineEdit(testing.TroopRespawn);
        ConsoleLineEdit.Edit = ArenaNpcField.MajorLineEdit(testing.TroopRespawn, ArenaNpcField.HoldLineEdit(testing.TroopRespawn));
        ConsoleLog.Info(ArenaNpcField.SurvivorHoldStartLine(testing.SurvivorHold, testing.TroopSurvivors));
        ArenaNpcField.UseRespawnRule(testing.TroopRespawn);
        ConsoleLog.Info(ArenaNpcField.RespawnStartLine(testing.TroopRespawn));
        ConsoleLineEdit.Edit = null;
        ArenaNpcField.UseMapRule(testing.TroopMap);
        ConsoleLog.Info(ArenaNpcField.MapStartLine(testing.TroopMap));
        UsePlayerMapRule(testing.PlayerMap);
        ConsoleLog.Info(PlayerMapStartLine(testing.PlayerMap));
        ArenaNpcField.UseBaseReserveRule(testing.TroopBaseReserve);
        ConsoleLog.Info(ArenaNpcField.BaseReserveStartLine(testing.TroopBaseReserve));
        UseBattleLocksRule(testing.BattleLocks);
        ConsoleLog.Info($"Battle locks: {testing.BattleLocks} ({BattleLocksDescription(testing.BattleLocks)}).");
        UseEmptyMatchRule(testing.EmptyMatch);
        UseFillInCombatRule(testing.FillInCombat);
        UseNpcHitTraceRule(testing.NpcHitTrace);
        ConsoleLog.Info(NpcHitTraceStartLine(testing.NpcHitTrace));
        BattleAiSeeds.Use(testing.AiSeed);
        ConsoleLog.Info(BattleAiSeeds.StartLine(testing.AiSeed));
        UseFillInCreditRule(testing.FillInCredit);
        UseFillInHitRule(testing.FillInHit);
        ConsoleLog.Info(FillInHitStartLine(testing.FillInHit, testing.Damage, testing.FillInCombat, testing.FillIns));
        UseAdvanceEffectsRule(testing.AdvanceEffects);
        UseMusouRegenRule(testing.MusouRegen);
        UseOwnerEventsRule(testing.OwnerEvents);
        UseRoleEventsRule(testing.RoleEvents);
        UseGuardAdvancesRule(testing.GuardAdvances);
        UseHealRule(testing.Heal);
        ConsoleLog.Info(HealStartLine(testing.Heal, testing.AdvanceEffects, testing.GuardAdvances));
        UseSpiritsRule(testing.Spirits);
        ConsoleLog.Info(SpiritsStartLine(testing.Spirits));
        UseLeechRule(testing.Leech);
        ConsoleLog.Info(LeechStartLine(testing.Leech, testing.AdvanceEffects, testing.NpcBars));
        UseBattlePhraseRule(testing.BattlePhrases);
        Game.MeleeMaps.Use(testing.MeleeMaps);
        Game.BattleLayoutRandomizer.Use(testing.RandomBattleLayouts);
        ConsoleLog.Info(Game.BattleLayoutRandomizer.StartLine(testing.RandomBattleLayouts));
        Game.CampaignMaps.Use(testing.CampaignMaps);
        ConsoleLog.Info(Game.CampaignMaps.StartLine());
        ConsoleLog.Info(Game.MeleeMaps.StartLine(testing.MeleeMaps));
        Game.ConfrontWireCodec.UseRowRule(testing.MeleeRows);
        LieutenantSkills.Use(testing.LieutenantSkills);
        ConsoleLog.Info($"Lieutenant skills: {testing.LieutenantSkills} (" + (testing.LieutenantSkills == LieutenantSkillsTestingRule.Table
            ? "every catalog lieutenant carries three; Heal, Rage, Awe, the five element skills, Empower, Weaken and Fury act on the server"
            : "no lieutenant has a skill") + ").");
        ConsoleLog.Info($"Melee rows: {testing.MeleeRows} (" + (testing.MeleeRows == MeleeRowsTestingRule.Cities
            ? "the battlefield's two cities and Attack 0 on both sides" : "both cities 0 and the Arena list's 0x7FFFFFFF") + ").");
        ConsoleLog.Info($"Battle phrases: {testing.BattlePhrases} (" + (testing.BattlePhrases == BattlePhraseTestingRule.Server
            ? "event 49 ids 32 / 33 when a player takes a base, 35 / 36 for the winners and the others at the end"
            : "the server sends none; the client shows the K.O. phrase itself at a withdrawal") + ").");
        ConsoleLog.Info($"Blocked hits: {testing.GuardAdvances} (" + (testing.GuardAdvances == GuardAdvancesTestingRule.Table
            ? "C2S 46 is relayed as 15; Recovery Guard heals a twentieth of the maximum a block, Berserk's blocked move deals its damage; " +
              "Drain Guard's counters are free, carry no element and drain a tenth of the enemy's gauge"
            : "C2S 46 is ignored") + ").");
        ConsoleLog.Info($"Musou regeneration: {testing.MusouRegen} (" + (testing.MusouRegen == MusouRegenTestingRule.Table
            ? "charge 4 x (1 + upgrades + Remedy + red Life) a second; the Remedy and red Life refill 2 a second each away from it"
            : "charge 4 a second, no refill on its own") + ").");
        ConsoleLog.Info(OwnerEventsStartLine(testing.OwnerEvents));
        UseSilentOwnerRule(testing.SilentOwner);
        if (SilentOwnerStartLine(testing.SilentOwner, _authority.Broker) is { } silentOwner) ConsoleLog.Info(silentOwner);
        ConsoleLog.Info(RoleEventsStartLine(testing.RoleEvents));
        UseBurnRule(testing.Burn);
        ConsoleLog.Info(BurnStartLine(testing.Burn, testing.ElementStates, BattleHitStun.Sets));
        UseBurnPathsRule(testing.BurnPaths);
        if (BurnPathsStartLine(testing.BurnPaths, testing.Burn) is { } burnPaths) ConsoleLog.Info(burnPaths);
        UseWeatherRule(testing.Weather);
        UseWeatherDamageRule(testing.WeatherDamage);
        ConsoleLog.Info(WeatherStartLine(testing.Weather, testing.WeatherDamage, testing.ElementDamage, testing.Damage, testing.Burn));
        UseElementStatesRule(testing.ElementStates);
        ConsoleLog.Info(ElementStatesStartLine(testing.ElementStates));
        ConsoleLog.Info($"Advance effects: {testing.AdvanceEffects} (" + (testing.AdvanceEffects == AdvanceEffectsTestingRule.Table
            ? "Fury, Rally, Fortify, Leech, Protect, Perseverance, Wither and Sacrifice's regeneration act on the server"
            : "the server-only advances change nothing") + ").");
        UseWitherLockRule(testing.WitherLock);
        ConsoleLog.Info(WitherLockStartLine(testing.WitherLock, testing.AdvanceEffects));
        UseLifeTwiceRule(testing.LifeTwice);
        ConsoleLog.Info(LifeTwiceStartLine(testing.LifeTwice));
        UseWindSlowRule(testing.WindSlow);
        ConsoleLog.Info(WindSlowStartLine(testing.WindSlow));
        Game.MeleeObjectives.Use(testing.MeleeModes);
        ConsoleLog.Info(Game.MeleeObjectives.StartLine(testing.MeleeModes));
        ConsoleLog.Info($"Fill-in combat: {testing.FillInCombat} (" + (testing.FillInCombat == FillInCombatTestingRule.On
            ? "the AI officers take and deal hits, fall as commanders and come back in their side's nearest base" : "hits on and by fill-ins change nothing") + ").");
        ConsoleLog.Info(FillInCreditStartLine(testing.FillInCredit, testing.FillInCombat));
        UseFillInBattlesRule(testing.FillInBattles);
        if (testing.FillInBattles == FillInBattlesTestingRule.OnePlayer) ConsoleLog.Info(FillInOnePlayerStartLine(testing.FillIns, testing.RoomStart)); else
        ConsoleLog.Info(FillInBattlesStartLine(testing.FillInBattles, testing.FillIns, testing.RoomStart));
        UseFillInDriversRule(testing.FillInDrivers);
        if (FillInDriversStartLine(testing.FillInDrivers, testing.FillIns, testing.RoomStart, testing.FillInCombat) is { } fillInDrivers)
            ConsoleLog.Info(fillInDrivers);
        Game.Scenario.ScenarioPvpEntries.Use(testing.ScenarioPvpEntries);
        if (Game.Scenario.ScenarioPvpEntries.StartLine(testing.ScenarioPvpEntries) is { } pvpEntries)
            ConsoleLog.Info(pvpEntries);
        Game.Scenario.ScenarioPvpWorld.Use(testing.ScenarioPvpWorld);
        if (Game.Scenario.ScenarioPvpWorld.StartLine(testing.ScenarioPvpWorld) is { } pvpWorld)
            ConsoleLog.Info(pvpWorld);
        UseEmptiedTeamRule(testing.EmptiedTeam);
        if (EmptiedTeamStartLine(testing.EmptiedTeam) is { } emptiedTeam)
            ConsoleLog.Info(emptiedTeam);
        BattleReward.Use(testing.BattleRewards);
        if (BattleReward.StartLine(testing.BattleRewards) is { } battleRewards)
            ConsoleLog.Info(battleRewards);
        Game.ArenaResultsProtocol.UseMockResults(testing.MockResults);
        if (Game.ArenaResultsProtocol.MockResultsStartLine(testing.MockResults) is { } mockResults)
            ConsoleLog.Info(mockResults);
        Game.ArenaResultsProtocol.UseResultsRank(testing.ResultsRank);
        if (Game.ArenaResultsProtocol.ResultsRankStartLine(testing.ResultsRank) is { } resultsRank)
            ConsoleLog.Info(resultsRank);
        SupportEffects.Use(testing.SupportEffects);
        if (SupportEffects.StartLine(testing.SupportEffects, testing.ServerItems) is { } supportEffects)
            ConsoleLog.Info(supportEffects);
        ConsoleLog.Info($"Empty battle: {testing.EmptyMatch} (" + (testing.EmptyMatch == EmptyMatchTestingRule.Continue
            ? "with disconnects stand, every leaver stays a COM and the battle runs to its end and is judged" : "the battle ends with no result when the last player leaves") + ").");
        ConsoleLog.Info($"Wooden boxes: {testing.Crates} (" + (testing.Crates == CrateTestingRule.Test
            ? "2 hide a weapon chest and 1 a gear chest; the others drop the Seal, the duck (400), grilled meat (200), a bun or nothing"
            : "2 hide a leather pouch and 2 the Seal; the others drop one of eight items") + ").");
        Game.TestPeriodAccounts.Use(testing.Accounts);
        Game.NewCharacterSetup.Use(testing.NewCharacters);
        ConsoleLog.Info($"Accounts: {testing.Accounts} (" + (testing.Accounts == AccountTestingRule.AutoCreate
            ? "test period: the first login with an unused name creates that account" : "created with account-create only") + "); " +
            $"new characters: {testing.NewCharacters} (" + (testing.NewCharacters == NewCharacterTestingRule.Ready
            ? "test period: First Battle completed and the starter weapon equipped at creation" : "the retail introductions and First Battle") + ").");
        UseWallRule(testing.Walls);
        ConsoleLog.Info(WallStartLine(testing.Walls));
        UseMachineRule(testing.Machines);
        ConsoleLog.Info(MachineStartLine(testing.Machines));
        UseBoundaryRule(testing.Boundaries);
        ConsoleLog.Info(BoundaryStartLine(testing.Boundaries));
        UseMapObjectsRule(testing.MapObjects);
        ConsoleLog.Info(MapObjectsStartLine(testing.MapObjects));
        Game.NewCharacterFurniture.Use(testing.HouseLayout);
        if (testing.Progression == ProgressionTestingRule.Retail) ConsoleLog.Info(Game.Scenario.RetailHouse.LayoutStartLine(testing.HouseLayout)); else
        ConsoleLog.Info(Game.NewCharacterFurniture.StartLine(testing.HouseLayout));
        Game.TailorGearPreview.Use(testing.TailorGearPreview);
        if (testing.TailorGearPreview)
            ConsoleLog.Info("Tailor Gear: purchase enabled on the JSON and PostgreSQL storage; the Wardrobe and ESC Gear list only the worn and purchased pieces; progression retail browses only.");
        Game.GearCloset.UsePages(testing.GearClosetPages);
        ConsoleLog.Info(Game.GearCloset.PagesStartLine(testing.GearClosetPages, testing.GearCloset));
        Game.GearSlots.Use(testing.GearSlots);
        ConsoleLog.Info(Game.GearSlots.StartLine(testing.GearSlots, testing.GearCloset, testing.GearClosetPages));
        Game.ArenaWireCodec.UseRoomTemper(testing.RoomTemper);
        ConsoleLog.Info(Game.ArenaWireCodec.RoomTemperStartLine(testing.RoomTemper, testing.Temper));
        UseFriendlyBombsRule(testing.FriendlyBombs);
        if (FriendlyBombsStartLine(testing.FriendlyBombs) is { } friendlyBombs)
            ConsoleLog.Info(friendlyBombs);
        Game.ArenaProtocol.UseUniversalMockBattles(testing.UniversalMockBattles);
        ConsoleLog.Info(Game.ArenaProtocol.UniversalMockBattlesStartLine());
        Game.ArenaProtocol.UseMockSides(testing.MockSides);
        ConsoleLog.Info(Game.ArenaProtocol.MockSidesStartLine(testing.UniversalMockBattles ? MockSidesTestingRule.Chosen : testing.MockSides));
        Game.ArenaRoomRegistry.UseRoomPreparation(testing.RoomPreparation);
        ConsoleLog.Info($"Room preparation: {testing.RoomPreparation} (" +
            (testing.RoomPreparation == RoomPreparationTestingRule.Timed
                ? "Short 3 minutes / Long 30 minutes; timer expiry starts the final countdown even if players are not ready"
                : "legacy 3-minute display, manual readiness required") + ").");
        Game.ArenaRoomRegistry.UseRoomStart(testing.RoomStart);
        ConsoleLog.Info(Game.ArenaRoomRegistry.RoomStartStartLine(testing.RoomStart, testing.FillIns, testing.FillInCombat));
        if (Game.ArenaRoomRegistry.RoomStartFillInLine(testing.RoomStart, testing.FillIns, testing.FillInCombat, testing.FillInHit,
                testing.FillInBattles) is { } roomStartFillIns)
            ConsoleLog.Info(roomStartFillIns);
        Game.ArenaProtocol.UseArenaForces(testing.ArenaForces);
        ConsoleLog.Info(Game.ArenaProtocol.ArenaForcesStartLine(testing.ArenaForces));
        Game.ArenaProtocol.UseArenaMaps(testing.ArenaMaps);
        ArenaBattleCodec.UseArenaMaps(testing.ArenaMaps);
        ConsoleLog.Info(Game.ArenaProtocol.ArenaMapsStartLine(testing.ArenaMaps));
        if (testing.OfficerBars == OfficerBarTestingRule.ShortAll)
            ConsoleLog.Info("Officer Life bars ShortAll: every officer prototype (2..53) above 300 in a Confront, the supply and base " +
                "officers too, carries the client maximum 300; the server's Life is sent in proportion.");
        ConsoleLog.Info($"Musou minimum per enemy struck: {testing.MusouMinimum} (" + (testing.MusouMinimum == MusouMinimumTestingRule.One
            ? "a move of power 1 or more earns at least 1 Musou per enemy struck" : "the formula alone; a small power on a small gauge earns 0") + ").");
        ConsoleLog.Info($"Vorpal damage on a player: {testing.VorpalDamage} (" + (testing.VorpalDamage == VorpalDamageTestingRule.Fixed
            ? "the vorpal minimum itself, whatever Attack and Defense give, then the Life correction" : "the vorpal minimum is a floor under the formula") + ").");
        ConsoleLog.Info($"Troops base meter: {testing.TroopMeter} (" + (testing.TroopMeter == TroopMeterTestingRule.TenSoldiers
            ? "one arrow per 10 soldiers felled, squad leaders not counted; the base falls after 100 members" : "8 x K.O.s / 100, every member counted") + ").");
        ConsoleLog.Info($"Supply base element: {testing.SupplyElement} (" + (testing.SupplyElement == SupplyElementTestingRule.White
            ? "0, white flames and no hit element; the client still knows the base by its type" : "0200.bin's 5, yellow flames, lightning for hits from inside it") + ").");
        ConsoleLog.Info($"Elemental Guard counter element: {testing.CounterElement} (" + (testing.CounterElement == CounterElementTestingRule.On
            ? "a counter with bit 0 scores its element share and a vorpal minimum and drain" : "a counter never scores an element or vorpal") + ").");
        ConsoleLog.Info($"NPC recovery in bases: {testing.NpcRecovery} (" + (testing.NpcRecovery == NpcRecoveryTestingRule.Plain
            ? "the base rate alone; the element and the supply multiply only the players'" : "as the players, the element and a standing supply multiply it") + ").");
        ConsoleLog.Info($"Second supply officer's drop: {testing.SupplyDrop} (" + (testing.SupplyDrop == SupplyDropTestingRule.Test
            ? "the healing item +100 (kind 24); supply officers carry no chest" : "two buns, or a chest when drawn") + ").");
        ConsoleLog.Info(OfficerDropStartLine(testing.OfficerDrop));
        ConsoleLog.Info(CaptainDropStartLine(testing.CaptainDrop));
        ConsoleLog.Info(LieutenantDropStartLine(testing.LieutenantDrop, testing.Lieutenants));
        ConsoleLog.Info($"Base types: {testing.BaseTypes} (" + (testing.BaseTypes == BaseTypesTestingRule.Pairs
            ? "drawn for every battle: one type per mirrored pair (Captain, Troops, Tower, Officer, Tank), a neutral base its own without Officer"
            : "Kind + 1, the same on every battle of a layout; no Tank base") + ").");
        if (testing.BaseElements == BaseElementsTestingRule.Each) ConsoleLog.Info(BattleBaseElements.EachElementsStartLine()); else
        ConsoleLog.Info(BattleBaseElements.ElementsStartLine(testing.BaseElements));
        if (testing.ReviveDelay == ReviveDelayTestingRule.Instant) ConsoleLog.Info(ReviveInstantStartLine()); else
        ConsoleLog.Info($"Revive delay: {testing.ReviveDelay} (" + (testing.ReviveDelay == ReviveDelayTestingRule.Client
            ? "4 s after the fall, the client's own gate" : "5 s after the fall") + ").");
        ConsoleLog.Info(WithdrawTimingStartLine(testing.WithdrawTiming));
        ConsoleLog.Info(EndSettleStartLine(testing.EndSettle));
        if (testing.WeaponDurability == WeaponDurabilityTestingRule.Wear)
            ConsoleLog.Info("Weapon durability Wear: records show the saved Temper Durability (100 for a copy that never wore); " +
                "after every battle each player's own tempered copy wears and at 0 loses a random star.");
        if (testing.BaseStats == BaseStatsTestingRule.TableNpc)
            ConsoleLog.Info("Base stats TableNpc: a player's own base also raises its hits on NPCs and lieutenants by its Attack percentage.");
        Game.ArenaWireCodec.UseArenaTimeRule(testing.ArenaTime);
        ConsoleLog.Info(Game.ArenaWireCodec.ArenaTimeStartLine(testing.ArenaTime));
        Game.ArenaWireCodec.UseRetreatPowerupRule(testing.RetreatPowerup);
        ConsoleLog.Info(Game.ArenaWireCodec.RetreatPowerupStartLine(testing.RetreatPowerup));
        UseChestOfficersRule(testing.ChestOfficers);
        ConsoleLog.Info(ChestOfficersStartLine(testing.ChestOfficers));
        ConsoleLog.Info(ArenaNpcField.RoleQuarantineStartLine(testing.RoleQuarantine));
        UseGuardEchoRule(testing.GuardEcho);
        ConsoleLog.Info(GuardEchoStartLine(testing.GuardEcho));
        UseGuardDrainRule(testing.GuardDrain);
        ConsoleLog.Info(GuardDrainStartLine(testing.GuardDrain));
        Game.MountSpeed.Use(testing.MountSpeed);
        ConsoleLog.Info(Game.MountSpeed.StartLine(testing.MountSpeed));
        Game.TownWeather.Use(testing.TownWeather);
        ConsoleLog.Info(Game.TownWeather.StartLine(testing.TownWeather));
        Game.CompanionAssignmentStore.Use(testing.CompanionAssignments);
        ConsoleLog.Info($"Companion assignments: {testing.CompanionAssignments} (" +
            (testing.CompanionAssignments == CompanionAssignmentsTestingRule.Saved
                ? "test-period mount/bodyguard selection saved per character"
                : "session-only selection") + ").");
        Game.ClientDisplaySettings.Use(testing.DisplaySettings);
        ConsoleLog.Info(Game.ClientDisplaySettings.StartLine(testing.DisplaySettings));
        Login.ClientBuildCheck.Use(testing.ClientBuild);
        ConsoleLog.Info(Login.ClientBuildCheck.StartLine(testing.ClientBuild));
        Game.RoomChat.Use(testing.RoomChat);
        ConsoleLog.Info(Game.RoomChat.StartLine());
        Game.Friends.Use(testing.Friends);
        ConsoleLog.Info(Game.Friends.StartLine());
        Game.FriendBlocks.Use(testing.FriendBlocks);
        ConsoleLog.Info(Game.FriendBlocks.StartLine());
        Game.Party.Use(testing.Party);
        ConsoleLog.Info(Game.Party.StartLine());
        Game.HouseVisit.Use(testing.HouseVisit);
        Game.HouseVisit.Announce(testing.Friends, testing.Progression);
        Game.TownEmote.Use(testing.Emotes);
        ConsoleLog.Info(Game.TownEmote.StartLine());
        Game.BattleTell.Use(testing.BattleTell);
        ConsoleLog.Info(Game.BattleTell.StartLine());
        if (Game.BattleTell.Warning() is { } unheard) ConsoleLog.Warning(unheard);
        Game.TellSound.Use(testing.TellSound);
        ConsoleLog.Info(Game.TellSound.StartLine());
        Game.ChatRateLimiter.Use(testing.ChatRates, testing.ChatRateValues);
        ConsoleLog.Info(Game.ChatRateLimiter.StartLine());
        if (Game.ChatRateLimiter.Warning() is { } uncounted) ConsoleLog.Warning(uncounted);
        Diagnostics.LogEscape.Use(testing.LogEscape);
        ConsoleLog.Info(Diagnostics.LogEscape.StartLine(testing.LogEscape));
        Diagnostics.LogLineBudget.Use(testing.LogLineBudget);
        ConsoleLog.Info(Diagnostics.LogLineBudget.StartLine(testing.LogLineBudget));
        Game.CityCommunal.Use(testing.Communal);
        ConsoleLog.Info(Game.CityCommunal.StartLine());
        LoadingRows.Use(testing.LoadingRows);
        ConsoleLog.Info(LoadingRows.StartLine());
        LieutenantBuffs.Use(testing.LieutenantBuffs);
        ConsoleLog.Info(LieutenantBuffs.StartLine(testing.LieutenantBuffs, testing.LieutenantSkills, testing.Lieutenants));
        LieutenantBuffs.Use(testing.LieutenantArmor);
        ConsoleLog.Info(LieutenantBuffs.ArmorStartLine(testing.LieutenantArmor, testing.Lieutenants));
        Game.Guild.Use(testing.Guild);
        ConsoleLog.Info(Game.Guild.StartLine());
        Game.GuildCreation.Use(testing.GuildCreation);
        ConsoleLog.Info(Game.GuildCreation.StartLine());
        Game.GuildTag.Use(testing.GuildNames);
        ConsoleLog.Info(Game.GuildTag.StartLine());
        Game.MainCommandPages.Use(testing.MainCommands);
        ConsoleLog.Info(Game.MainCommandPages.StartLine());
        Game.Cooking.Use(testing.Cooking);
        ConsoleLog.Info(Game.Cooking.StartLine());
        Game.PlayerStatus.Use(testing.PlayerStatus);
        ConsoleLog.Info(Game.PlayerStatus.StartLine());
        if (Game.PlayerStatus.Warning() is { } menuless) ConsoleLog.Warning(menuless);
        Game.CommunicationSettings.Use(testing.CommunicationSettings);
        ConsoleLog.Info(Game.CommunicationSettings.StartLine());
        Game.FriendSharing.Use(testing.FriendSharing);
        ConsoleLog.Info(Game.FriendSharing.StartLine());
        if (Game.FriendSharing.Warning() is { } friendless) ConsoleLog.Warning(friendless);
        Game.RoomCommands.Use(testing.RoomCommands);
        ConsoleLog.Info(Game.RoomCommands.StartLine());
    }

    private static PersistenceTestingRule _persistenceRule = PersistenceTestingRule.None;

    /// <summary>How a finished match's result reaches the storage (testing.persistence).</summary>
    public static PersistenceTestingRule PersistenceRule => _persistenceRule;

    /// <summary>Refuses, as the start does, a value the server does not run, before it is kept.</summary>
    public static void UsePersistenceRule(PersistenceTestingRule rule)
    {
        Persistence.Gateway.PersistenceGateway.Validate(rule);
        _persistenceRule = rule;
    }
}
