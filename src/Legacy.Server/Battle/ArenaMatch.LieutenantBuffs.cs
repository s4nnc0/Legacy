using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    /// <summary>
    /// A lieutenant's armor on a client: its own 0, the value sent, or that value to be sent again since the lieutenant fell.
    /// </summary>
    private enum HyperSeen : byte { Own, Sent, Again }

    /// <summary>The armor a client holds by itself (nothing sent, or the last value sent was the client's own).</summary>
    private const byte OwnArmor = 0;

    private readonly LieutenantBuffsTestingRule _lieutenantBuffs = LieutenantBuffs.Rule;
    private readonly LieutenantArmorTestingRule _lieutenantArmor = LieutenantBuffs.ArmorRule;

    /// <summary>
    /// What each client holds: the steps of events 59 and 61, the armor of event 57 (sent value + 1), and the lieutenant's.
    /// </summary>
    private readonly sbyte[] _seenSearch = new sbyte[Views * Views];
    private readonly sbyte[] _seenElement = new sbyte[Views * Views];
    private readonly byte[] _seenArmor = new byte[Views * Views];
    private readonly HyperSeen[] _seenHyper = new HyperSeen[Views * Views];

    private readonly bool[] _steadfast = new bool[Views];
    private readonly DateTimeOffset[] _armorAfter = new DateTimeOffset[Views];
    private DateTimeOffset _nextBuffTick;
    private int _buffLines;

    private bool LieutenantBuffsOn => _lieutenantBuffs != LieutenantBuffsTestingRule.Off && LieutenantSkillsOn;

    private bool LieutenantArmorOn => _lieutenantArmor != LieutenantArmorTestingRule.Off && _lieutenants != LieutenantTestingRule.Off;

    /// <summary>
    /// What a counted skill does under wire or withdraw; the skills the server settles by itself stay with <see cref="ApplySkill"/>.
    /// </summary>
    private string BuffSkill(int target, LieutenantSkill skill, DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        switch (skill)
        {
            case LieutenantSkill.Lethargy:
                return Lethargy(target, now, outbound);
            case LieutenantSkill.Confuse:
                return Confuse(target, outbound);
            case LieutenantSkill.Stun:
                return "the client's own reaction to the hit, nothing sent";
            case LieutenantSkill.Rally:
                return "no effect is known";
            case LieutenantSkill.IronWall:
            case LieutenantSkill.Vision:
            case LieutenantSkill.Stealth:
            case LieutenantSkill.Assist:
            case LieutenantSkill.Empower:
            case LieutenantSkill.Weaken:
            case >= LieutenantSkill.Flame and <= LieutenantSkill.Fury:
                ref var until = ref _skillUntil[target * LieutenantSkills.Count + (int)skill];
                if (_lieutenantBuffs == LieutenantBuffsTestingRule.Withdraw)
                    until = DateTimeOffset.MaxValue;
                else
                    HoldSkill(target, skill, now);
                ReconcileBuffs(now, outbound);
                return until == DateTimeOffset.MaxValue ? "holds until the player falls" : $"holds for {(until - now).TotalSeconds:0} s";
            default:
                return ApplySkill(target, skill, now, outbound);
        }
    }

    /// <summary>Event 58 kind 5 to every seat that holds the player.</summary>
    private string Lethargy(int target, DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        var left = Math.Min(ClientSlowCap, SlowTicksLeft(target, now) + LieutenantBuffs.LethargyTicks);
        for (var viewer = 0; viewer < Views; viewer++)
            if (BuffSeat(viewer) && (viewer == target || RoleBound(viewer, target)))
                Queue(outbound, viewer, ArenaBattleCodec.TimedEffect(new ArenaBattleCodec.Events(), target, ArenaBattleCodec.SlowEffect,
                    LieutenantBuffs.LethargyTicks));
        (_slowFrom[target], _slowUntil[target]) = (now, now + TimeSpan.FromSeconds((double)left / ClientTicksPerSecond));
        return $"event 58 slow +{LieutenantBuffs.LethargyTicks} ticks, {left} left";
    }

    /// <summary>
    /// Event 60 to every seat, and the ring empty on the server and in its copy of every client; nothing when all are empty.
    /// </summary>
    private string Confuse(int target, Dictionary<long, List<byte[]>> outbound)
    {
        var flasks = _flasks[target];
        var held = flasks != 0;
        for (var viewer = 0; viewer < Views; viewer++)
            held |= BuffSeat(viewer) && _seenFlasks[View(viewer, target)] != 0;
        if (!held)
            return "no flask to lose";
        _flasks[target] = 0;
        for (var viewer = 0; viewer < Views; viewer++)
        {
            if (!BuffSeat(viewer))
                continue;
            Queue(outbound, viewer, ArenaBattleCodec.EmptyRing(new ArenaBattleCodec.Events(), target));
            _seenFlasks[View(viewer, target)] = 0;
        }
        return $"flasks {flasks} -> 0, event 60";
    }

    private bool BuffSeat(int viewer) => _seats[viewer] is { Populated: true, Connected: true };

    /// <summary>The recovery factor of Assist on the player's urns, Protect and Elixir: 1 without it.</summary>
    private int AssistOf(int participant) =>
        LieutenantBuffsOn && SkillHolds(participant, LieutenantSkill.Assist) ? LieutenantBuffs.AssistRecovery : 1;

    /// <summary>The client raised its armor for the participant's Steadfastness: the advance's timer runs and its type is 24.</summary>
    private bool SteadfastRuns(int participant, DateTimeOffset now) =>
        now < _advanceUntil[participant] && _advanceType[participant] == LieutenantBuffs.Steadfastness;

    /// <summary>
    /// Once a second: the ends of the skills, the returns of the lieutenants and a Steadfastness's end reach the clients.
    /// </summary>
    private void LieutenantBuffTick(DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        if (now < _nextBuffTick)
            return;
        _nextBuffTick = now + TimeSpan.FromSeconds(1);
        ReconcileBuffs(now, outbound);
    }

    /// <summary>
    /// Sends every seat the values that differ from what its client holds, in one packet a seat; nothing once the battle is over.
    /// </summary>
    private void ReconcileBuffs(DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        if (Outcome is not null)
            return;
        NoteSteadfastEnds(now);
        for (var viewer = 0; viewer < Views; viewer++)
            if (BuffSeat(viewer) && BuffsFor(viewer, now) is { } events)
                Queue(outbound, viewer, events);
    }

    /// <summary>
    /// A Steadfastness that ended (or was replaced) since the last look: the clients lower the armor by 3 in a moment, so no event 57
    /// before that.
    /// </summary>
    private void NoteSteadfastEnds(DateTimeOffset now)
    {
        if (!LieutenantBuffsOn)
            return;
        for (var participant = 0; participant < Views; participant++)
        {
            var runs = SteadfastRuns(participant, now);
            if (_steadfast[participant] && !runs)
                _armorAfter[participant] = now + LieutenantBuffs.SteadfastEndWait;
            _steadfast[participant] = runs;
        }
    }

    /// <summary>
    /// The events that bring the viewer's client to the match's values, null when it holds them; the viewer then counts as holding them.
    /// </summary>
    private ArenaBattleCodec.Events? BuffsFor(int viewer, DateTimeOffset now)
    {
        ArenaBattleCodec.Events? events = null;
        for (var index = 0; index < Participants.Count; index++)
        {
            var participant = Participants[index];
            var p = participant.Index;
            if (p is < 0 or >= Views)
                continue;
            if (LieutenantBuffsOn)
            {
                StepFor(ref events, viewer, p, now);
                ArmorFor(ref events, viewer, participant, now);
            }
            if (LieutenantArmorOn)
                HyperFor(ref events, viewer, p);
        }
        return events;
    }

    private void StepFor(ref ArenaBattleCodec.Events? events, int viewer, int p, DateTimeOffset now)
    {
        var at = View(viewer, p);
        var search = (Holds(p, LieutenantSkill.Vision, now) ? LieutenantBuffs.SearchStep : 0) -
            (Holds(p, LieutenantSkill.Stealth, now) ? LieutenantBuffs.SearchStep : 0);
        if (_seenSearch[at] != search)
        {
            _seenSearch[at] = (sbyte)search;
            ArenaBattleCodec.SearchRange(events ??= new(), p, (uint)(ArenaBattleCodec.NoStep + search));
            BuffLine(viewer, p, "event 59 step", search);
        }
        var element = (Holds(p, LieutenantSkill.Empower, now) ? 1 : 0) - (Holds(p, LieutenantSkill.Weaken, now) ? 1 : 0);
        if (_seenElement[at] != element)
        {
            _seenElement[at] = (sbyte)element;
            ArenaBattleCodec.ElementDefense(events ??= new(), p, (uint)(ArenaBattleCodec.NoStep + element));
            BuffLine(viewer, p, "event 61 step", element);
        }
    }

    private void ArmorFor(ref ArenaBattleCodec.Events? events, int viewer, ArenaParticipant participant, DateTimeOffset now)
    {
        var p = participant.Index;
        ref var seen = ref _seenArmor[View(viewer, p)];
        var ironWall = Holds(p, LieutenantSkill.IronWall, now);
        if (!ironWall && seen == OwnArmor || now < _armorAfter[p])
            return;
        var armor = LieutenantBuffs.PlayerArmor(ironWall, LieutenantBuffs.ItemArmor(SpecialItemOf(participant)), _steadfast[p]);
        if (seen == armor + 1)
            return;
        // Without Iron Wall and Steadfastness the value sent is the client's own.
        seen = ironWall || _steadfast[p] ? (byte)(armor + 1) : OwnArmor;
        ArenaBattleCodec.ArmorLevel(events ??= new(), participant.Spawn.ObjectId, armor);
        BuffLine(viewer, p, "event 57 armor", (int)armor);
    }

    /// <summary>
    /// The lieutenant's armor while its master's Lieutenant upgrade is 1 or more and it stands; its fall makes it due again.
    /// </summary>
    private void HyperFor(ref ArenaBattleCodec.Events? events, int viewer, int master)
    {
        ref var seen = ref _seenHyper[View(viewer, master)];
        if (_ltDown[master] && seen == HyperSeen.Sent)
            seen = HyperSeen.Again;
        if (_ltRow[master] is not { } row || !_ltPresent[master] || _ltDown[master] || !SeenBy(viewer, master))
            return;
        var hyper = _typeFiveLevel[master] >= 1;
        if (seen == (hyper ? HyperSeen.Sent : HyperSeen.Own))
            return;
        seen = hyper ? HyperSeen.Sent : HyperSeen.Own;
        ArenaBattleCodec.ArmorLevel(events ??= new(), row.ObjectId, hyper ? LieutenantBuffs.HyperArmor : 0);
        BuffLine(viewer, master, "event 57 lieutenant armor", hyper ? (int)LieutenantBuffs.HyperArmor : 0);
    }

    private bool Holds(int participant, LieutenantSkill skill, DateTimeOffset now) =>
        now < _skillUntil[participant * LieutenantSkills.Count + (int)skill];

    /// <summary>
    /// After an upgrade's event 1: one of type 5 set the lieutenant's armor back on every client that took it, one of type 24 raised the
    /// player's.
    /// </summary>
    private void BuffsAfterUpgrade(int participant, byte type, Dictionary<long, List<byte[]>> outbound)
    {
        if (type == LevelledUpgradeType)
            for (var viewer = 0; viewer < Views; viewer++)
                _seenHyper[View(viewer, participant)] = HyperSeen.Own;
        if (type == LevelledUpgradeType || type is 9 or >= 15 and <= 62)
            ReconcileBuffs(_clock(), outbound);
    }

    /// <summary>
    /// A fall ended the skills: the neutral steps leave with it, and the armor is every client's own again at the withdrawal, which also
    /// ends a Steadfastness's timer.
    /// </summary>
    private void BuffsFell(int participant, Dictionary<long, List<byte[]>> outbound)
    {
        var now = _clock();
        for (var viewer = 0; viewer < Views; viewer++)
            _seenArmor[View(viewer, participant)] = OwnArmor;
        _armorAfter[participant] = _steadfast[participant] || now < _armorAfter[participant]
            ? _reviveAt[participant] + LieutenantBuffs.SteadfastEndWait
            : default;
        _steadfast[participant] = false;
        ReconcileBuffs(now, outbound);
    }

    /// <summary>A population: the client's bootstrap holds no step and no armor; the values of the moment, for its reply.</summary>
    private List<byte[]> LateBuffs(int viewer, int sequence)
    {
        for (var participant = 0; participant < Views; participant++)
        {
            var at = View(viewer, participant);
            (_seenSearch[at], _seenElement[at], _seenArmor[at], _seenHyper[at]) = (0, 0, OwnArmor, HyperSeen.Own);
        }
        var now = _clock();
        NoteSteadfastEnds(now);
        return Outcome is null && BuffsFor(viewer, now) is { } events ? [events.Build(sequence)] : [];
    }

    private void BuffLine(int viewer, int participant, string what, int value)
    {
        if (_buffLines >= LieutenantBuffs.TraceLines)
            return;
        _buffLines++;
        AuthorityLine($"lieutenant buffs: p{participant} {what} {value} to p{viewer}.");
    }
}
