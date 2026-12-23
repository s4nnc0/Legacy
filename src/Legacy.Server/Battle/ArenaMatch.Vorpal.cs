using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

/// <summary>Vorpal hits (<see cref="VorpalTestingRule"/>).</summary>
public sealed partial class ArenaMatch
{
    private static VorpalTestingRule _vorpalRule = VorpalTestingRule.Off;

    /// <summary>The rule of every match started afterwards (set once at start).</summary>
    public static void UseVorpalRule(VorpalTestingRule rule) => _vorpalRule = rule;

    public static VorpalTestingRule VorpalRule => _vorpalRule;

    /// <summary>Hit report flags bit 0: the victim's client gave the hit an element.</summary>
    public const byte ElementHitFlag = 0x01;

    /// <summary>The Phoenix Advanced Upgrade (class 11 + 14): the element on every hit without flag 8.</summary>
    public const byte PhoenixAdvanceType = 25;

    /// <summary>The vorpal minimum of an element level: 15 + 5 × level.</summary>
    public static int VorpalMinimum(int level) => 15 + 5 * level;

    internal readonly record struct VorpalHit(int Attacker, int Victim, int Minimum, int Drain);

    /// <summary>The vorpal verdict of the hit being judged (null for any other hit).</summary>
    private VorpalHit? _vorpal;

    private readonly bool[] _musouDirty = new bool[ArenaBattleCodec.RoleCount];

    /// <summary>Lines of hits with another element or none (fire and ice orbs, True Musou rows, moves with their own element).</summary>
    private int _elementTrace;
    private const int ElementTraceLines = 100;

    /// <summary>Lines of vorpal verdicts and drains, budgets of their own.</summary>
    private int _vorpalPlayerTrace;
    private int _vorpalNpcTrace;
    private const int VorpalPlayerTraceLines = 150;
    private const int VorpalNpcTraceLines = 50;
    private int _vorpalOnPlayers;
    private int _vorpalOnNpcs;
    private int _attackersDrained;
    private int _playersDrained;
    private int _vorpalEmpty;
    private int _vorpalSkippedActive;

    private enum DrainResult { Drained, Empty, NoGauge, Running }

    private bool VorpalLine(int victim) =>
        victim >= 0 ? _vorpalPlayerTrace++ < VorpalPlayerTraceLines : _vorpalNpcTrace++ < VorpalNpcTraceLines;

    private static string Why(DrainResult result) => result switch
    {
        DrainResult.Empty => " (empty)",
        DrainResult.NoGauge => " (no gauge)",
        DrainResult.Running => " (Musou running, not drained)",
        _ => "",
    };

    /// <summary>The element the victim's client gave the reported hit, as far as the server can rebuild it.</summary>
    private (int Element, int Level, string Source) ElementOf(int attacker, ClientHitDetail hit, bool describe = true)
    {
        if (_seats[attacker] is not { Musou: { ActionSet: >= 0 and var set } })
            return (-1, 0, "no action set");
        if (SpiritMovesOn && SpiritSetOf(attacker) is >= 0 and var spiritSet) set = spiritSet;
        var move = BattleMoveElements.Of(set, hit);
        if (!move.Known)
            return (-1, 0, "move not known");
        if (move.Natural >= 0)
            return (move.Natural, 0, "the move's own element");
        if (move.TrueMusou)
            return (BattleMoveElements.Fire, 0, "True Musou");
        var item = Find(attacker)?.Loadout?.SpecialItemId ?? 0;
        var phoenix = !move.Carrier && _clock() < _advanceUntil[attacker] && _advanceType[attacker] == PhoenixAdvanceType &&
            !BattleItemElements.IsSpiritOrSoul(item);
        if (!move.Carrier && !phoenix)
            return (-1, 0, "the move carries no element");
        var (element, level) = BattleItemElements.Of(item);
        if (element == 0 && BaseHitElement(attacker) is { Element: > 0 } own)
            return (own.Element, BattleBaseElements.HitLevel, describe ? $"{(phoenix ? "Phoenix, " : "")}base {own.Base}, item {item} has no orb" : "");
        if (WeaponElementOn && element == 0 && WeaponImbueElement(attacker) is { } imbue) return imbue;
        return element > 0
            ? (element, level, describe ? $"{(phoenix ? "Phoenix, " : "")}item {item}" : "")
            : (-1, 0, describe ? $"{(phoenix ? "Phoenix, " : "")}item {item} has no element" : "");
    }

    /// <summary>The vorpal verdict of the reported hit of <paramref name="attacker"/> on a player (or −1 for an NPC).</summary>
    private VorpalHit? VorpalOf(int attacker, int victim)
    {
        CountGearEvasion(attacker, victim);
        if (_reportedHit is not { } hit || (hit.Flags & ElementHitFlag) == 0 || CounterWithoutElement(attacker, hit.Flags))
            return null;
        var describe = _elementTrace < ElementTraceLines ||
            (victim >= 0 ? _vorpalPlayerTrace < VorpalPlayerTraceLines : _vorpalNpcTrace < VorpalNpcTraceLines);
        var (element, level, source) = ElementOf(attacker, hit, describe);
        level += SkillElementLevel(attacker, element);
        if (WeaponElementOn) level += WeaponElementLevel(attacker, element);
        if (VorpalLevelsSum && element == BattleMoveElements.Vorpal) level = ElementLevel(attacker, element);
        VorpalHit? verdict = null;
        var resisted = 0;
        if (_vorpalRule != VorpalTestingRule.Off && element == BattleMoveElements.Vorpal)
        {
            // Each of the victim's pieces with a vorpal imbue takes a level: 5 from the minimum; none is left at 15 + 5 × level.
            resisted = ResistedLevels(victim, BattleMoveElements.Vorpal);
            var minimum = Math.Max(0, VorpalMinimum(level) - 5 * resisted);
            // A vorpal imbue that is the hit's only vorpal: 5 per level, not an orb's 15 + 5 × level.
            if (WeaponElementOn && source == WeaponImbueSource) minimum = ImbueVorpalMinimum(level, resisted);
            if (minimum > 0)
            {
                verdict = new VorpalHit(attacker, victim, minimum, _vorpalRule == VorpalTestingRule.Full ? minimum : minimum / 2);
                if (victim >= 0) _vorpalOnPlayers++;
                else _vorpalOnNpcs++;
            }
        }
        if (element == BattleMoveElements.Vorpal ? VorpalLine(victim) : _elementTrace++ < ElementTraceLines)
            ConsoleLog.Info($"Arena match {Id}: element hit p{attacker} -> {(victim >= 0 ? $"p{victim}" : "NPC")} ({Move()} flags " +
                $"0x{hit.Flags:X2}): element {(element < 0 ? "unknown" : element.ToString())} ({source})" +
                (verdict is { } v ? $", vorpal minimum {v.Minimum}, drain {v.Drain}" : _vorpalRule == VorpalTestingRule.Off ? ", rule off" : "") +
                (resisted > 0 ? verdict is null ? $", resisted by {resisted} gear piece(s): no minimum, no drain" : $" (gear -{resisted})" : "") + ".");
        return verdict;
    }

    /// <summary>
    /// A vorpal hit on a player takes at least the vorpal minimum (exactly it under <see cref="VorpalDamageTestingRule.Fixed"/>).
    /// </summary>
    private int VorpalFloor(int damage) => _vorpal is { Victim: >= 0 } vorpal ? VorpalOnPlayer(damage, vorpal.Minimum) : damage;

    /// <summary>After an accepted vorpal hit: the drain from the attacker's gauge and from a struck player's that stands.</summary>
    private void DrainForVorpal(int attacker, int victim, bool victimFell, Dictionary<long, List<byte[]>> outbound)
    {
        if (_vorpal is not { } vorpal || vorpal.Attacker != attacker)
            return;
        var before = _seats[attacker]?.Musou?.Value;
        var attackerResult = DrainMusou(attacker, vorpal.Drain, outbound);
        var victimBefore = victim >= 0 ? _seats[victim]?.Musou?.Value : null;
        var victimResult = victim >= 0 && !victimFell ? DrainMusou(victim, vorpal.Drain, outbound) : DrainResult.NoGauge;
        if (attackerResult == DrainResult.Drained) _attackersDrained++;
        if (victimResult == DrainResult.Drained) _playersDrained++;
        NoteMusouDrained(attacker, before, _seats[attacker]?.Musou?.Value, own: true);
        if (victim >= 0) NoteMusouDrained(victim, victimBefore, _seats[victim]?.Musou?.Value, own: false);
        // A hit on an NPC by an attacker whose gauge is empty is counted, not written.
        var worth = victim >= 0 || attackerResult is DrainResult.Drained or DrainResult.Running;
        if (worth && VorpalLine(victim))
            ConsoleLog.Info($"Arena match {Id}: vorpal drain {vorpal.Drain}: p{attacker} Musou {before} -> {_seats[attacker]?.Musou?.Value}" +
                Why(attackerResult) +
                (victim >= 0 ? $", p{victim} {victimBefore} -> {_seats[victim]?.Musou?.Value}{(victimFell ? " (fell)" : Why(victimResult))}" : "") + ".");
    }

    /// <summary>What a drain took: nothing from no gauge, an empty gauge, or a Musou that runs (the last two counted).</summary>
    private DrainResult DrainMusou(int participant, int amount, Dictionary<long, List<byte[]>> outbound)
    {
        if (_seats[participant] is not { Musou: { } gauge } || amount <= 0)
            return DrainResult.NoGauge;
        if (gauge.Active)
        {
            _vorpalSkippedActive++;
            return DrainResult.Running;
        }
        var before = gauge.Value;
        gauge.Spend(amount);
        if (gauge.Value == before)
        {
            _vorpalEmpty++;
            return DrainResult.Empty;
        }
        _musouDirty[participant] = true;
        if (gauge.Value == 0 && _guardOn[participant])
            EndGuard(participant, "Musou 0 (vorpal)", outbound);
        return DrainResult.Drained;
    }

    /// <summary>One line at the end of a match that saw a vorpal verdict.</summary>
    private void LogVorpalSummary()
    {
        if (_vorpalOnPlayers + _vorpalOnNpcs > 0)
            ConsoleLog.Info($"Arena match {Id}: vorpal ({_vorpalRule}): {_vorpalOnPlayers} hit(s) on players, {_vorpalOnNpcs} on NPCs; " +
                $"drained {_attackersDrained} attacker(s) and {_playersDrained} struck player(s); not drained: {_vorpalEmpty} empty, " +
                $"{_vorpalSkippedActive} while Musou ran.");
    }

    /// <summary>An Advanced Upgrade of <paramref name="type"/> for the participant, as a Flask Upgrade key press gives it.</summary>
    internal void UseAdvancedUpgrade(int participant, byte type)
    {
        lock (_gate)
            ApplyFlaskTimer(participant, type, UpgradeLevelCap);
    }

    /// <summary>
    /// Event 38 of every gauge a report changed, to every client in its own projection (role 0 for the gauge's owner): the reporter's in
    /// its reply, the others queued.
    /// </summary>
    private void SendChangedGauges(int reporter, ArenaBattleCodec.Events own, Dictionary<long, List<byte[]>> outbound)
    {
        for (var participant = 0; participant < _musouDirty.Length; participant++)
        {
            if (!_musouDirty[participant])
                continue;
            _musouDirty[participant] = false;
            if (_seats[participant] is not { Musou: { } gauge })
                continue;
            foreach (var seat in PopulatedSeats(-1))
            {
                var role = ArenaBattleCodec.RoleOf(seat.Participant, participant);
                if (seat.Participant == reporter)
                    ArenaBattleCodec.Musou(own, role, gauge.Value);
                else
                    if (SpawnedRoleEvents) QueueGauge(outbound, seat.Participant, participant, gauge.Value); else
                    Queue(outbound, seat.Participant, ArenaBattleCodec.Musou(new ArenaBattleCodec.Events(), role, gauge.Value));
            }
        }
    }

    public int VorpalSkippedWhileActive { get { lock (_gate) return _vorpalSkippedActive; } }
}
