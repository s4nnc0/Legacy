using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Game.Scenario;
using Legacy.Server.Persistence;

namespace Legacy.Server.Battle.Scenario;

internal static partial class QuestBattle
{
    private static readonly ConcurrentDictionary<int, (int Room, long Generation, QuestBattleTable.Row Battle)> Armed = new();
    private static readonly ConditionalWeakTable<BattleSessionContext, QuestMissionRuntime> Runtimes = new();

    /// <summary>The battle of the room <paramref name="admission"/> names (one a character, the latest wins).</summary>
    internal static void Arm(BattleAdmission admission, QuestBattleTable.Row battle)
    {
        ArgumentNullException.ThrowIfNull(admission);
        ArgumentNullException.ThrowIfNull(battle);
        Armed[admission.CharacterId] = (admission.RoomId, admission.Generation, battle);
        // An arm without the room's Battle Preparations choice carries no item (QuestBattle.Items.cs).
        Picks.TryRemove(admission.CharacterId, out _);
    }

    /// <summary>The character's armed battle is gone (Withdraw, Leave, Close, a new login): no later admission takes it.</summary>
    internal static void Disarm(int characterId)
    {
        Armed.TryRemove(characterId, out _);
        Picks.TryRemove(characterId, out _);
    }

    /// <summary>Takes the battle armed for exactly this admission (character, room and generation).</summary>
    internal static bool TryTake(BattleAdmission admission, out QuestBattleTable.Row battle)
    {
        battle = null!;
        if (!Armed.TryGetValue(admission.CharacterId, out var armed) || armed.Room != admission.RoomId || armed.Generation != admission.Generation ||
            !Armed.TryRemove(new KeyValuePair<int, (int, long, QuestBattleTable.Row)>(admission.CharacterId, armed)))
            return false;
        battle = armed.Battle;
        return true;
    }

    internal static bool TryGet(BattleSessionContext session, out QuestMissionRuntime runtime) => Runtimes.TryGetValue(session, out runtime!);

    /// <summary>The 02:06 of the armed battle and its runtime on the session; false when no battle is armed for the admission.</summary>
    internal static bool TryBootstrap(BattleSessionContext session, int sequence, Character character, ClientWeaponDefinition weapon,
        BattleAdmission admission, TimeProvider clock, IGameRepository repository, out BattleProtocolResult result)
    {
        result = BattleProtocolResult.None;
        if (!TryTake(admission, out var battle))
            return false;
        var equipped = character.Weapons.FirstOrDefault(item => item.Id == character.EquippedWeaponInstanceId);
        // testing.progression retail: a city quest with officers draws its k for this battle, before the 02:06 (QuestBattle.CityDraw.cs).
        var draw = CityDrawFor(admission.CharacterId, battle);
        var bootstrap = QuestBattleCodec.BuildBootstrap(sequence, character, weapon, battle, equipped, draw);
        // The room's special item in the player's record (participant wire 20), taken with the battle (QuestBattle.Items.cs).
        var pick = TakePick(admission, battle);
        QuestBattleCodec.WriteSpecialItem(bootstrap, pick.Special);
        var runtime = new QuestMissionRuntime(battle, clock);
        // The same k names the officers in the runtime (QuestMissionRuntime.CityEvent.cs).
        runtime.UseCityDraw(draw);
        // The items of the room's choice: the support item for the record, the special item's effects (QuestMissionRuntime.ItemEffects.cs).
        runtime.UseRetailItems(pick, QuestBattleCodec.SpecialEffectsOn(bootstrap), session.ConnectionId);
        // The sides of the hits from the bytes the client gets (QuestMissionRuntime.RetailDamage.cs); a new runtime, its levels 0.
        runtime.UseRetailDamage(PveRetailSides.For(bootstrap, character, repository, admission.AccountId, admission.CharacterId, $"Quest {battle.Task}"),
            session.ConnectionId);
        // The battle's Musou gauge, empty at the start, for every quest battle (QuestMissionRuntime.PveMusou.cs).
        runtime.UsePveMusou(PveMusou.For(weapon.CatalogId, character.Gender), session.ConnectionId);
        // Aged Wine (47) in the record: the client starts its gauge full, the model too (QuestMissionRuntime.ItemEffects.cs).
        runtime.StartRetailItemsMusou();
        // The flask ring the client resolves from the same 02:06: the weapon's layout, world 0x12..0x1C, the mode, wire 38, the special
        // item (QuestMissionRuntime.Flasks.cs).
        runtime.UseFlaskRing(CampaignFlaskRing.LayoutOf(weapon.CatalogId), TemperRecordOf(bootstrap),
            bootstrap[QuestBattleCodec.ConfigurationOffset + TutorialBattleBootstrapCodec.ConfigurationMissionModeOffset], bootstrap[QuestBattleCodec.ConfigurationOffset + RetreatPowerupWire],
            pick.Special, bootstrap[QuestBattleCodec.ConfigurationOffset + RetailItemEffects.EquippedItemsWire]);
        // A Courtyard quest with tower bases: the weapon and the siege rule of its hits on towers (QuestMissionRuntime.CourtyardTowers.cs).
        if (runtime.IsCourtyard)
            runtime.UseCourtyardSiege(weapon.CatalogId, ArenaMatch.SiegeRule);
        Runtimes.AddOrUpdate(session, runtime);
        ConsoleLog.Info($"Battle[{session.ConnectionId}] quest {battle.Task} battle (retail): mode 9, map {battle.Map}, CAPF {battle.CapfEntry}, " +
            $"{battle.TimeLimitSeconds} s, texts T{battle.TextTable} ({battle.TextCount}); weapon {weapon.CatalogId}.");
        result = BattleProtocolResult.Bootstrap(bootstrap, admission);
        return true;
    }

    /// <summary>The configuration's wire 38.</summary>
    internal const int RetreatPowerupWire = 38;

    /// <summary>
    /// The eleven temper bytes of participant 0's weapon in the 02:06 (world 0x12..0x1C, <see cref="PveRetailSides.TemperRecordOffset"/>).
    /// </summary>
    internal static WeaponTemperRecord TemperRecordOf(ReadOnlySpan<byte> bootstrap)
    {
        var record = bootstrap.Slice(PveRetailSides.TemperRecordOffset, WeaponTemperRecord.Length);
        return new WeaponTemperRecord(record[0], record[1], record[2], record[3], record[4], record[5], record[6], record[7], record[8], record[9],
            record[10]);
    }

    /// <summary>02:08's answer: the player, phase 0 and the first texts of the poll (the session is active from it).</summary>
    internal static BattleProtocolResult Ready(BattleSessionContext session, QuestMissionRuntime runtime, int sequence)
    {
        var packets = runtime.BuildPlayerReady(sequence).ToList();
        // The player's event 32 is in this answer: event 38 may follow from now (QuestMissionRuntime.PveMusou.cs), and the special item's
        // periods start (QuestMissionRuntime.ItemEffects.cs).
        if (packets.Count > 0)
        {
            runtime.BindPveMusou();
            runtime.BindRetailItems();
        }
        if (session.Phase == BattleSessionPhase.Active)
            runtime.Poll(sequence, packets);
        return BattleProtocolResult.Many(packets);
    }

    /// <summary>The world events of a quest battle (accepted by the session already): hits, Musou, event 72, the polls, the end.</summary>
    internal static BattleProtocolResult World(BattleSessionContext session, QuestMissionRuntime runtime, uint sequence,
        IReadOnlyList<ClientWorldObservation> observations, ReadOnlySpan<byte> payload, bool acknowledge, GameReturnRegistry returns,
        IGameRepository repository)
    {
        var outbound = unchecked((int)sequence);
        var packets = new List<byte[]>();
        if (session.Phase == BattleSessionPhase.Active)
            foreach (var observation in observations)
            {
                if (observation.Kind == ClientWorldObservationKind.MusouRequest)
                    runtime.AnswerMusouRequest(outbound, packets);
                else if (observation.Kind == ClientWorldObservationKind.Action)
                {
                    // The gauge mirrors the client's Musou spending (QuestMissionRuntime.PveMusou.cs).
                    runtime.PveMusouObserveAction(observation.Action);
                    runtime.ObserveMotion(observation.Action.Role, observation.Action.X, observation.Action.Z);
                }
                else if (observation.Kind == ClientWorldObservationKind.FlaskUpgrade)
                    // The [I] key: S2C event 1 with the client's own type, or nothing (QuestMissionRuntime.Flasks.cs).
                    runtime.TryFlaskUpgrade(outbound, packets);
                else if (observation.Kind == ClientWorldObservationKind.SceneHit)
                    // 546: a crate or a pot of the scene, event 46 and its content (QuestMissionRuntime.Obtaining.cs); nothing in another
                    // quest.
                    runtime.TrySceneHit(observation.SceneHit.Role, observation.SceneHit.SceneObject, outbound, packets);
                else if (observation.Kind == ClientWorldObservationKind.ItemPickup)
                    runtime.TryPickup(observation.ItemPickup.Role, observation.ItemPickup.Slot, observation.ItemPickup.X, observation.ItemPickup.Z, outbound, packets);
                else if (observation.Kind == ClientWorldObservationKind.Combat)
                {
                    runtime.NoteRetailHit(observation.HitDetail);
                    // An accepted hit of the player or on it raises the gauge (QuestMissionRuntime.PveMusou.cs).
                    if (runtime.TryHit(outbound, observation.Combat.AttackerRole, observation.Combat.TargetRole, packets))
                        runtime.PveMusouAfterHit(observation.Combat.AttackerRole, observation.Combat.TargetRole, observation.HitDetail);
                }
            }
        if (session.Phase == BattleSessionPhase.Active)
            runtime.AnswerMusouFinishes(payload, outbound, packets);
        if (acknowledge)
            packets.Add(TutorialStageCodec.BuildHeartbeatAcknowledgement(outbound));
        // At most one event 38 for the answer, before the poll and the end's packets (QuestMissionRuntime.PveMusou.cs).
        runtime.PveMusouFlush(outbound, packets);
        return Poll(session, runtime, outbound, packets, returns, repository);
    }

    /// <summary>A scheduled wake of a quest battle.</summary>
    internal static BattleProtocolResult Scheduled(BattleSessionContext session, QuestMissionRuntime runtime, GameReturnRegistry returns,
        IGameRepository repository) => Poll(session, runtime, session.LastWorldEventSequence, [], returns, repository);

    private static BattleProtocolResult Poll(BattleSessionContext session, QuestMissionRuntime runtime, int sequence, List<byte[]> packets,
        GameReturnRegistry returns, IGameRepository repository)
    {
        if (session.Phase == BattleSessionPhase.Active)
        {
            // A fault of the battle's own state is written and the poll's packets so far still go.
            try
            {
                runtime.Poll(sequence, packets);
            }
            catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or OverflowException)
            {
                ConsoleLog.Warning($"Battle[{session.ConnectionId}] quest {runtime.Battle.Task}: the poll stopped at {runtime.Elapsed.TotalSeconds:0.000} s " +
                    $"({exception.Message}); {packets.Count} packet(s) of it go, the connection stays.");
            }
        }
        if (!runtime.Terminal || session.Admission is not { } admission || !session.TryFinishQuest())
            return packets.Count == 0 ? BattleProtocolResult.None : BattleProtocolResult.Many(packets);
        var elapsed = runtime.EndedAt ?? runtime.Elapsed;
        var result = new TutorialAttemptResult(Guid.NewGuid(), admission.AccountId, admission.CharacterId, admission.Generation,
            admission.SourceConnectionId, TutorialAttemptOutcome.Victory, elapsed, runtime.Knockouts, runtime.Evaluation);
        QuestBattleEnd.Record(repository, session.ConnectionId, admission, runtime, result);
        if (!returns.TryArmResults(admission, session.LoginToken, session.RemoteAddress, TimeSpan.FromMinutes(1), result))
            ConsoleLog.Warning($"Battle[{session.ConnectionId}] quest {runtime.Battle.Task}: the Results return could not be armed.");
        ConsoleLog.Info($"Battle[{session.ConnectionId}] quest {runtime.Battle.Task} battle over (retail): {runtime.Ending}, grade {runtime.Evaluation}, " +
            $"K.O.s {runtime.Knockouts}, withdrawals {runtime.Withdrawals}, at {elapsed.TotalSeconds:0.000} s.");
        packets.Add(TutorialRetailGrade.BuildEvaluation(sequence, runtime.Evaluation));
        var terminal = packets.Count;
        packets.Add(TutorialStageCodec.BuildOutcome(TutorialRetailGrade.Selector));
        packets.Add(TutorialStageCodec.BuildSettlement(BattleOpcode.BattleResultPrimary));
        packets.Add(TutorialStageCodec.BuildSettlement(BattleOpcode.BattleResultSecondary));
        return BattleProtocolResult.Terminal(packets, terminal, TimeSpan.FromMilliseconds(500));
    }
}
