using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    private readonly LieutenantSkillsTestingRule _lieutenantSkills = LieutenantSkills.Rule;
    private readonly DateTimeOffset[] _skillUntil = new DateTimeOffset[ArenaBattleCodec.RoleCount * LieutenantSkills.Count];
    private int _skillLines;

    private bool LieutenantSkillsOn => _lieutenantSkills == LieutenantSkillsTestingRule.Table;

    private bool SkillHolds(int participant, LieutenantSkill skill) =>
        LieutenantSkillsOn && participant is >= 0 and < ArenaBattleCodec.RoleCount &&
        _clock() < _skillUntil[participant * LieutenantSkills.Count + (int)skill];

    public bool SkillHoldsOn(int participant, LieutenantSkill skill) { lock (_gate) return SkillHolds(participant, skill); }

    private void HoldSkill(int participant, LieutenantSkill skill, DateTimeOffset now)
    {
        ref var until = ref _skillUntil[participant * LieutenantSkills.Count + (int)skill];
        until = (until > now ? until : now) + LieutenantSkills.CastDuration;
    }

    /// <summary>A fall ends every lasting skill on the player.</summary>
    private void ClearSkills(int participant) =>
        Array.Clear(_skillUntil, participant * LieutenantSkills.Count, LieutenantSkills.Count);

    /// <summary>One more level of <paramref name="element"/> while that element's skill holds on the attacker.</summary>
    private int SkillElementLevel(int attacker, int element) =>
        element is >= 1 and <= 5 && SkillHolds(attacker, (LieutenantSkill)((int)LieutenantSkill.Flame + element - 1)) ? 1 : 0;

    /// <summary>Empower's level of resistance on the struck player, less Weaken's.</summary>
    private int SkillResistLevels(int participant) =>
        (SkillHolds(participant, LieutenantSkill.Empower) ? 1 : 0) - (SkillHolds(participant, LieutenantSkill.Weaken) ? 1 : 0);

    private bool SkillFury(int participant) => SkillHolds(participant, LieutenantSkill.Fury);

    /// <summary>The reported hit is a skill's that takes no Life (a hit on an NPC or a lieutenant then changes nothing).</summary>
    private bool HarmlessSkillHit() =>
        LieutenantSkillsOn && _reportedHit is { } hit && LieutenantSkills.TryKindOfAttack(hit.AttackId, out var skill) &&
        !LieutenantSkills.Damages(skill);

    /// <summary>
    /// A lieutenant's hit on a player: true when it was a skill that is settled here (an effect, or nothing); false leaves it to the hit's
    /// damage (no skill, or one that takes Life).
    /// </summary>
    private bool LieutenantSkillOnPlayer(int reporter, WorldHit combat, int master, DateTimeOffset now,
        Dictionary<long, List<byte[]>> outbound)
    {
        if (!LieutenantSkillsOn || _reportedHit is not { } hit || !LieutenantSkills.TryKindOfAttack(hit.AttackId, out var skill) ||
            LieutenantSkills.Damages(skill))
            return false;
        var target = ArenaBattleCodec.ParticipantOf(reporter, combat.TargetWire);
        var slot = LieutenantSkills.SlotOf(Find(master)?.Loadout?.Lieutenant, skill);
        var ally = Find(target) is { } struck && struck.Team == TeamOfMaster(master);
        var refusal = target != reporter ? "the target's own client reports it"
            : Find(target) is null ? "no such participant"
            : _down[target] || _health[target] == 0 ? "a fallen player"
            : slot < 0 ? "the lieutenant does not hold the skill"
            : slot >= _typeFiveLevel[master] ? $"slot {slot + 1} needs Lieutenant upgrade {slot + 1}, the master has {_typeFiveLevel[master]}"
            : ally != LieutenantSkills.ForAllies(skill) ? "the wrong side"
            : "";
        if (refusal.Length > 0)
        {
            SkillLine($"p{master}'s lieutenant {skill} on p{target} ignored: {refusal}");
            return true;
        }
        var note = LieutenantBuffsOn ? BuffSkill(target, skill, now, outbound) : ApplySkill(target, skill, now, outbound);
        SkillLine($"p{master}'s lieutenant {skill} (slot {slot + 1}) on p{target}: {note}");
        return true;
    }

    private string ApplySkill(int target, LieutenantSkill skill, DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        switch (skill)
        {
            case LieutenantSkill.Heal:
            {
                var before = _health[target];
                HealPlayer(target, LieutenantSkills.HealLife, outbound);
                return $"Life {before} -> {_health[target]}/{_maximum[target]}";
            }
            case LieutenantSkill.Rage:
            case LieutenantSkill.Awe:
            {
                if (_seats[target] is not { Musou: { } gauge })
                    return "no gauge";
                if (gauge.Active)
                    return "its Musou runs, the gauge stays";
                var before = gauge.Value;
                if (skill == LieutenantSkill.Rage)
                    gauge.Regenerate(gauge.Maximum);
                else
                    gauge.Spend(gauge.Maximum);
                if (gauge.Value != before)
                    _musouDirty[target] = true;
                if (gauge.Value == 0 && _guardOn[target])
                    EndGuard(target, "Musou 0 (Awe)", outbound);
                return $"Musou {before} -> {gauge.Value}/{gauge.Maximum}";
            }
            case >= LieutenantSkill.Flame and <= LieutenantSkill.Fury:
            case LieutenantSkill.Empower:
            case LieutenantSkill.Weaken:
                HoldSkill(target, skill, now);
                return $"holds for {(_skillUntil[target * LieutenantSkills.Count + (int)skill] - now).TotalSeconds:0} s";
            default:
                return "the client's own effect, nothing on the server";
        }
    }

    /// <summary>The master's Lieutenant upgrade level, as the ring's type 5 gives it.</summary>
    internal void UseLieutenantUpgrade(int participant, int level)
    {
        lock (_gate)
            _typeFiveLevel[participant] = Math.Clamp(level, 0, UpgradeLevelCap);
    }

    private void SkillLine(string text)
    {
        if (LieutenantBuffsOn) { if (_skillLines++ < 120) AuthorityLine($"skill, {text}."); } else
        if (_skillLines++ < 120)
            ConsoleLog.Info($"Arena match {Id}: skill, {text}.");
    }
}
