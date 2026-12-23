using System.Numerics;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Game;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    /// <summary>Who landed the hit: not a player and not a COM (a COM keeps its participant and takes the players' path).</summary>
    private enum AiWindSource { Npc = 0, Lieutenant = 1, FillIn = 2 }

    private const int AiWindSources = 3;

    internal enum AiWindWhy { MoveUnknown = 0, OwnElement = 1, TrueMusou = 2, NoCarrier = 3, NoOwnBase = 4, OwnBase = 5 }

    private const int AiWindWhys = 6;

    /// <summary>The lines of AI hits that a carrier move made, judged not wind, a match writes at most (queued).</summary>
    public const int AiWindTraceLines = 40;

    private readonly int[] _aiWindJudged = new int[AiWindSources];
    private readonly int[] _aiWindHits = new int[AiWindSources];
    private readonly int[] _aiWindSlows = new int[AiWindSources];
    private readonly int[] _aiWindWhy = new int[AiWindWhys];
    private int _aiWindTrace;

    /// <summary>This match's rule is <see cref="WindSlowTestingRule.OwnBase"/>.</summary>
    private bool WindSlowOwnBase => _windSlow == WindSlowTestingRule.OwnBase;

    /// <summary>The start line of testing.windSlow ownBase.</summary>
    private static string WindSlowOwnBaseStartLine() =>
        $"Wind slow: {WindSlowTestingRule.OwnBase} (as {WindSlowTestingRule.Players}; also the hit of an NPC, a lieutenant or a fill-in " +
        "officer on a player that its own client reports with bit 0 is a wind hit when the client's order gives wind: the move's own " +
        "element, else fire for True Musou, else for a carrier move (0x20000) the element of the attacker's own base, the base of " +
        "its cell owned by its side with an urn standing; the same event 58 kind 5 " +
        $"({WindSlowTicks} ticks from the last hit, a top-up below {WindSlowLeast} not sent) to that player and every seat that got " +
        "its event 32; Wind Ward, frozen and fallen players excepted).";

    /// <summary>The stat row of a model.</summary>
    internal static int ClientRowOfModel(int model, int force) => model switch
    {
        >= 0xB8 and <= 0xFD => 70 * force + model - 0x40,
        >= 0x34 and <= 0x6F => model - 0x34,
        >= 0xFE and <= 0x17A => model + 0x7CF,
        0xAA or 0xAB => model - 0x40,
        >= 0x17B and <= 0x17E => model - 0x109,
        _ => 0,
    };

    internal static (AiWindWhy Why, int Element) AiElementOf(BattleMoveElements.Move move, int ownBaseElement)
    {
        if (!move.Known)
            return (AiWindWhy.MoveUnknown, -1);
        if (move.Natural >= 0)
            return (AiWindWhy.OwnElement, move.Natural);
        if (move.TrueMusou)
            return (AiWindWhy.TrueMusou, BattleMoveElements.Fire);
        if (!move.Carrier)
            return (AiWindWhy.NoCarrier, -1);
        return ownBaseElement is >= 1 and <= 5 ? (AiWindWhy.OwnBase, ownBaseElement) : (AiWindWhy.NoOwnBase, -1);
    }

    /// <summary>The move of a reported hit: the attack record of an attack object (any set), else the motion row of the set.</summary>
    internal static BattleMoveElements.Move AiMove(int set, ClientHitDetail hit) =>
        hit.AttackId < ClientHitDetail.NoAttack ? BattleMoveElements.Of(0, hit) : set >= 0 ? BattleMoveElements.Of(set, hit) : default;

    /// <summary>The ACTT set of an NPC role's actor (its row's byte 6); -1 while the server does not know it.</summary>
    private int AiNpcSet(ushort role)
    {
        if (_npcForces is not { } forces || !NpcStatTable.Loaded || _npcs.SourceOfRole(role) is not { } source ||
            !NpcModelsOf(source.Prototype, out var leader, out var member))
            return -1;
        var force = source.Team <= 1 ? forces[source.Team] : source.Team == 2 ? NeutralForce : 0;
        var model = _npcs.IsClientLeader(role) ? leader : member;
        return NpcStatTable.TryGetRow(ClientRowOfModel(model, force), out _, out _, out var set) ? set : -1;
    }

    /// <summary>The ACTT set of a master's lieutenant: its weapon's (catalog byte 18); -1 while the server does not know it.</summary>
    private int AiLieutenantSet(int master) =>
        // testing.campaignDamage retail loads the table for the hits of a Campaign battle; without testing.npcStats it changes nothing
        // here.
        CampaignDamage.On && !NpcStatsOn ? -1 :
        NpcStatTable.TryGetWeapon(Find(master)?.Loadout?.Lieutenant?.Weapon ?? GenericLieutenantWeapon, out _, out var set) ? set : -1;

    /// <summary>The cell of a role by its owner's last report, else the struck player's cell.</summary>
    private (int X, int Z) AiCell(ushort id, int target) =>
        id < _npcPlaced.Length && _npcPlaced[id]
            ? (_npcPlaces[id].X / 2500, _npcPlaces[id].Z / 2500)
            : (_positions[target].X / 50, _positions[target].Z / 50);

    internal static bool AiOwnBaseCounts(CampaignMeleeBase? home, int team, byte owner, bool fallen, byte urnsBroken) =>
        team is >= 0 and <= 2 && home is { IsFake: false } && owner == team + 1 && !(home.IsSupply && fallen) &&
        BitOperations.PopCount(urnsBroken) < UrnsPerBase;

    private (int Element, int Base) AiOwnBaseElement(int team, (int X, int Z) cell)
    {
        if (BaseAtCell(cell.X, cell.Z) is not { } home ||
            !AiOwnBaseCounts(home, team, _npcs.OwnerOf(home.Index), _npcs.HasFallen(home.Index), _urnsBroken[home.Index]))
            return (0, -1);
        return BaseElement(home.Index) is >= 1 and <= 5 and var element ? (element, home.Index) : (0, -1);
    }

    /// <summary>The reported hit carries an element the struck player's client chose (bit 0), and is not a counter without one.</summary>
    private bool AiElementHit(out ClientHitDetail hit)
    {
        hit = _reportedHit ?? default;
        return _reportedHit is not null && (hit.Flags & ElementHitFlag) != 0 && !CounterWithoutElement(hit.Flags);
    }

    /// <summary>After NpcHitsPlayer's DamagePlayer: the NPC role's hit on the player.</summary>
    private void SlowForNpcWind(ushort role, int team, int target, bool fell, DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        if (AiElementHit(out var hit))
            SlowForAiWind(AiWindSource.Npc, role, AiMove(AiNpcSet(role), hit), team, AiCell(role, target), hit, target, fell, now, outbound);
    }

    /// <summary>After LieutenantHitsPlayer's DamagePlayer: the master's lieutenant's hit on the player.</summary>
    private void SlowForLieutenantWind(int master, int target, bool fell, DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        if (AiElementHit(out var hit))
            SlowForAiWind(AiWindSource.Lieutenant, master, AiMove(AiLieutenantSet(master), hit), TeamOfMaster(master),
                AiCell(LieutenantIdOf(master), target), hit, target, fell, now, outbound);
    }

    /// <summary>After FillInHitsPlayer's DamagePlayer: the fill-in's hit on the player.</summary>
    private void SlowForFillInWind(int place, int target, bool fell, DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        if (AiElementHit(out var hit))
            SlowForAiWind(AiWindSource.FillIn, place, AiMove(FillInHitSet(), hit), place % 2,
                (_positions[target].X / 50, _positions[target].Z / 50), hit, target, fell, now, outbound);
    }

    /// <summary>
    /// The element the struck player's client gave the AI attacker's hit; a wind one slows the player as <see cref="SlowForWind"/> does for
    /// a player's.
    /// </summary>
    private void SlowForAiWind(AiWindSource source, int attacker, BattleMoveElements.Move move, int team, (int X, int Z) cell,
        ClientHitDetail hit, int target, bool fell, DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        _aiWindJudged[(int)source]++;
        var (element, home) = move.Carrier && move.Natural < 0 && !move.TrueMusou ? AiOwnBaseElement(team, cell) : (0, -1);
        var (why, chosen) = AiElementOf(move, element);
        _aiWindWhy[(int)why]++;
        if (chosen != WindElement)
        {
            if ((why is AiWindWhy.MoveUnknown or AiWindWhy.NoOwnBase or AiWindWhy.OwnBase) && _aiWindTrace < AiWindTraceLines)
            {
                _aiWindTrace++;
                AuthorityLine($"{AiWindName(source, attacker)} hit on p{target} ({Move()}): {AiWhyText(why, chosen, home, cell)}, not wind.");
            }
            return;
        }
        _aiWindHits[(int)source]++;
        var line = _windSlowTrace < WindSlowTraceLines;
        var hitName = line ? $"{AiWindName(source, attacker)} wind hit on p{target} ({Move()}, {AiWhyText(why, chosen, home, cell)})" : "";
        var ward = Find(target) is { } struck ? SpecialItemOf(struck) : (ushort)0;
        string? exception = null;
        if (fell || _down[target] || _gone[target])
        {
            _slowFell++;
            exception = "fell";
        }
        else if (BattleItemElements.Has(ward, WindWardItem))
        {
            _slowWard++;
            exception = $"Wind Ward (item {ward})";
        }
        else if (FrozenInReport(target))
        {
            _slowFrozen++;
            exception = $"frozen (C2S 16 state {OwnElementState(target)})";
        }
        if (exception is not null)
        {
            if (line && _windSlowTrace++ < WindSlowTraceLines)
                AuthorityLine($"{hitName} not slowed: {exception}.");
            return;
        }
        var ticks = WindSlowTicks - SlowTicksLeft(target, now);
        if (ticks < WindSlowLeast)
        {
            _slowRefreshSkips++;
            if (line && _windSlowTrace++ < WindSlowTraceLines)
                AuthorityLine($"{hitName}: slow refreshed only (+{ticks} ticks, below {WindSlowLeast}), not sent.");
            return;
        }
        _aiWindSlows[(int)source]++;
        SendSlow(target, ticks, now, hitName, line, outbound);
    }

    private static string AiWindName(AiWindSource source, int attacker) => source switch
    {
        AiWindSource.Npc => $"NPC role {attacker}",
        AiWindSource.Lieutenant => $"p{attacker}'s lieutenant",
        _ => $"fill-in p{attacker}",
    };

    private static string AiWhyText(AiWindWhy why, int element, int home, (int X, int Z) cell) => why switch
    {
        AiWindWhy.MoveUnknown => "the move is not known (melee, action set not known)",
        AiWindWhy.OwnElement => $"the move's own element {element}",
        AiWindWhy.TrueMusou => "True Musou, fire",
        AiWindWhy.NoCarrier => "the move carries no element",
        AiWindWhy.NoOwnBase => $"carrier move, no own base element in cell {cell.X},{cell.Z}",
        _ => $"carrier move, own base {home} element {element} in cell {cell.X},{cell.Z}",
    };

    /// <summary>One line at the end of a match that judged an AI attacker's hit with an element.</summary>
    private void LogWindSlowOwnBaseSummary()
    {
        if (AiWindSummary() is { } line)
            ConsoleLog.Info($"Arena match {Id}: {line}");
    }

    private string? AiWindSummary()
    {
        // The counters move only under ownBase: every hook that reaches SlowForAiWind is behind WindSlowOwnBase.
        var judged = _aiWindJudged[0] + _aiWindJudged[1] + _aiWindJudged[2];
        if (judged == 0)
            return null;
        return $"wind slow (OwnBase): AI hits with an element {judged} (NPC {_aiWindJudged[0]}, lieutenant {_aiWindJudged[1]}, fill-in " +
            $"{_aiWindJudged[2]}); wind {_aiWindHits[0]}/{_aiWindHits[1]}/{_aiWindHits[2]}, slowed {_aiWindSlows[0]}/{_aiWindSlows[1]}/" +
            $"{_aiWindSlows[2]}; move not known {_aiWindWhy[0]}, own element {_aiWindWhy[1]}, True Musou {_aiWindWhy[2]}, no carrier " +
            $"{_aiWindWhy[3]}, no own base element {_aiWindWhy[4]}, own base {_aiWindWhy[5]}.";
    }
}
