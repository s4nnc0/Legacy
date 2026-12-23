using System.Runtime.CompilerServices;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;

namespace Legacy.Server.Battle.Scenario;

internal static partial class CampaignRetailDamage
{
    /// <summary>At most this many lines each way (the player's hits, the hits on the player) a battle.</summary>
    internal const int TraceLines = 60;

    private sealed partial class State(PveRetailSides sides, ushort playerMaximum, string tag)
    {
        public PveRetailSides Sides { get; } = sides;
        public ushort PlayerMaximum { get; set; } = playerMaximum;
        public string Tag { get; } = tag;
        public ClientHitDetail? Hit { get; set; }
        public bool ForceWarned { get; set; }
        public int OnNpcs, OnNpcsKept, OnPlayer, OnPlayerKept, LinesOnNpcs, LinesOnPlayer;
    }

    private static readonly ConditionalWeakTable<CampaignBattleRuntime, State> States = new();

    /// <summary>
    /// The 02:06 of a Campaign battle: the sides of its hits from <paramref name="bootstrap"/> (the bytes the client gets), then the answer
    /// itself; null sides (one WARN) keep every hit.
    /// </summary>
    internal static BattleProtocolResult Bootstrap(BattleSessionContext session, CampaignBattleRuntime runtime, byte[] bootstrap, Character character,
        ushort weapon, IGameRepository repository, BattleAdmission admission)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(admission);
        Use(runtime, PveRetailSides.For(bootstrap, character, repository, admission.AccountId, admission.CharacterId, $"Campaign {runtime.Plan.Campaign}"),
            ArenaBattleProtocol.LifeOf(weapon), session.ConnectionId);
        // The special item of the player's record and its effects (CampaignRetailEffects.cs).
        CampaignRetailEffects.Use(runtime, bootstrap, session.Clock, session.ConnectionId);
        return BattleProtocolResult.Bootstrap(bootstrap, admission);
    }

    /// <summary>The battle's sides (null: every hit, one WARN line) and the client's maximum of the player.</summary>
    internal static void Use(CampaignBattleRuntime runtime, PveRetailSides? sides, ushort playerMaximum, long connectionId)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        var tag = $"Battle[{connectionId}]";
        if (sides is null)
        {
            States.Remove(runtime);
            ConsoleLog.Warning($"{tag} Campaign {runtime.Plan.Campaign} hits: the bootstrap, its NPC stat file (wire 71) or the weapon's row is not " +
                "the server's; every hit 400 / 120 unchanged.");
            return;
        }
        States.AddOrUpdate(runtime, new State(sides, playerMaximum, tag));
        ConsoleLog.Info($"{tag} Campaign {runtime.Plan.Campaign} hits: {sides.Describe()}; the player's client maximum {playerMaximum}.");
    }

    internal static bool HasSides(CampaignBattleRuntime runtime) => States.TryGetValue(runtime, out _);

    /// <summary>The move of the hit about to be judged (the report's motion and attack id).</summary>
    internal static void Note(CampaignBattleRuntime runtime, ClientHitDetail? hit)
    {
        if (States.TryGetValue(runtime, out var state))
            state.Hit = hit;
    }

    /// <summary>
    /// The Life left after an accepted hit into <paramref name="remaining"/> (the flat one on entry); false when the player's move deals
    /// nothing (power 0): the hit is not taken.
    /// </summary>
    internal static bool TryRemaining(CampaignBattleRuntime runtime, byte attacker, CampaignNpcSource? attackerSource, int attackerMember, byte target,
        CampaignNpcSource? targetSource, int targetMember, ushort life, ref ushort remaining)
    {
        if (!States.TryGetValue(runtime, out var state))
            return true;
        var hit = state.Hit;
        state.Hit = null;
        if (attacker == 0 && targetSource is { } struck)
        {
            var leader = targetMember == struck.GroupSize - 1;
            if (state.Sides.GroupOf(struck.Prototype, struck.ObjectId, out var why) is not { } group)
                return KeptOnNpc(state, target, hit, why, life, remaining);
            var shown = state.Sides.ClientMaximumOf(struck.Prototype, leader);
            if (shown == 0)
                return KeptOnNpc(state, target, hit, $"prototype {struck.Prototype} has no base Life", life, remaining);
            var player = PlayerNow(runtime, state);
            var power = PveDamage.PlayerPowerOf(player.ActionSet, hit);
            if (power < 0)
                return KeptOnNpc(state, target, hit, "the move's power is not known", life, remaining);
            var maximum = leader ? struck.LeaderHealth : struck.SubordinateHealth;
            var client = PveDamage.PlayerOnNpc(player.Attack, group.Defense, power, life, maximum);
            var server = PveDamage.ToServer(client, maximum, shown);
            state.OnNpcs++;
            if (state.LinesOnNpcs < TraceLines)
            {
                state.LinesOnNpcs++;
                ConsoleLog.Info($"{state.Tag} Campaign hit: p0 (Attack {player.Attack}, set {player.ActionSet}) -> role {target} (prototype " +
                    $"{struck.Prototype} {(leader ? "leader" : "member")}, object {struck.ObjectId}, row {group.Row}, Defense {group.Defense}, Life " +
                    $"{life}/{maximum}, client {shown}): {Move(hit)} power {power}, {client} -> server {server} [formula {state.OnNpcs} / kept {state.OnNpcsKept}].");
            }
            // A move of power 0 deals nothing (PveDamage.PlayerOnNpc): the body keeps its Life and the client is sent nothing.
            if (power == 0)
                return false;
            remaining = (ushort)Math.Max(0, life - server);
            return true;
        }
        if (target == 0 && attackerSource is { } striker)
        {
            var leader = attackerMember == striker.GroupSize - 1;
            if (state.Sides.GroupOf(striker.Prototype, striker.ObjectId, out var why) is not { } group)
                return KeptOnPlayer(state, attacker, hit, why, life, remaining);
            var set = leader ? group.LeaderSet : group.MemberSet;
            var power = PveDamage.NpcPowerOf(set, hit);
            var player = PlayerNow(runtime, state);
            var client = PveDamage.NpcOnPlayer(group.Attack, player.Defense, power, life, CampaignBattleRuntime.ParticipantHealth);
            var server = PveDamage.ToServer(client, CampaignBattleRuntime.ParticipantHealth, state.PlayerMaximum);
            state.OnPlayer++;
            if (state.LinesOnPlayer < TraceLines)
            {
                state.LinesOnPlayer++;
                ConsoleLog.Info($"{state.Tag} Campaign hit: role {attacker} (prototype {striker.Prototype} {(leader ? "leader" : "member")}, object " +
                    $"{striker.ObjectId}, row {group.Row}, Attack {group.Attack}, set {set}) -> p0 (Defense {player.Defense}, Life {life}/" +
                    $"{CampaignBattleRuntime.ParticipantHealth}, client {state.PlayerMaximum}): {Move(hit)} power {power}, {client} -> server {server} " +
                    $"[formula {state.OnPlayer} / kept {state.OnPlayerKept}].");
            }
            remaining = (ushort)Math.Max(1, life - server);
            return true;
        }
        // testing.campaignDamage retail: a hit between NPCs (CampaignRetailDamage.TestPeriod.cs).
        if (CampaignDamage.On && attacker != 0 && target != 0) remaining = (ushort)Math.Max(0, life - BetweenNpcs);
        return true;
    }

    private static bool KeptOnNpc(State state, byte target, ClientHitDetail? hit, string why, ushort life, ushort remaining)
    {
        state.OnNpcsKept++;
        WarnForce(state, why);
        if (state.LinesOnNpcs < TraceLines)
        {
            state.LinesOnNpcs++;
            ConsoleLog.Info($"{state.Tag} Campaign hit: p0 -> role {target}: {Move(hit)} {why}, kept ({life - remaining}) " +
                $"[formula {state.OnNpcs} / kept {state.OnNpcsKept}].");
        }
        return true;
    }

    private static bool KeptOnPlayer(State state, byte attacker, ClientHitDetail? hit, string why, ushort life, ushort remaining)
    {
        state.OnPlayerKept++;
        WarnForce(state, why);
        if (state.LinesOnPlayer < TraceLines)
        {
            state.LinesOnPlayer++;
            ConsoleLog.Info($"{state.Tag} Campaign hit: role {attacker} -> p0: {Move(hit)} {why}, kept ({life - remaining}) " +
                $"[formula {state.OnPlayer} / kept {state.OnPlayerKept}].");
        }
        return true;
    }

    /// <summary>One WARN a battle for a group in a Force outside 0..29.</summary>
    private static void WarnForce(State state, string why)
    {
        if (state.ForceWarned || !why.StartsWith("Force ", StringComparison.Ordinal))
            return;
        state.ForceWarned = true;
        ConsoleLog.Warning($"{state.Tag} Campaign hits: {why}; the hits of such groups stay 400 / 120.");
    }

    private static string Move(ClientHitDetail? hit) => hit is not { } detail ? "no detail,"
        : detail.AttackId < ClientHitDetail.NoAttack ? $"motion {detail.Motion} attack {detail.AttackId},"
        : $"motion {detail.Motion} melee,";
}
