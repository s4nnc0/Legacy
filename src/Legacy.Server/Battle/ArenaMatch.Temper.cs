using Legacy.Server.Diagnostics;
using Legacy.Server.Game;

namespace Legacy.Server.Battle;

/// <summary>The temper upgrades of a PvP battle, as every client applies them to a participant.</summary>
public sealed partial class ArenaMatch
{
    private const int TemperStats = 5;

    private bool EnhancedStart => (Rules.Mode is 0 or 1) && Rules.RetreatPowerup == ArenaWireCodec.RetreatPowerupEnhanced;
    private byte StartingTemperMode => EnhancedStart ? ArenaBattleCodec.ArenaMode : Rules.Mode;

    internal const uint ConfigurationFlags = 0;

    /// <summary>0x40000 / 0x80000 of the configuration flags stop the Life / Musou added by an upgrade.</summary>
    private const uint NoLifeGain = 0x40000, NoMusouGain = 0x80000;

    private readonly byte[] _temperLevel = new byte[ArenaBattleCodec.RoleCount * TemperStats];
    private readonly ushort[] _baseMaximum = new ushort[ArenaBattleCodec.RoleCount];
    private readonly WeaponTemperRecord[] _temper = new WeaponTemperRecord[ArenaBattleCodec.RoleCount];

    private static int Slot(int participant, TemperStat stat) => participant * TemperStats + (stat - TemperStat.Life);

    /// <summary>The frozen weapon record of a participant (zero when no loadout carries one).</summary>
    public WeaponTemperRecord TemperOf(int participant) =>
        participant is >= 0 and < ArenaBattleCodec.RoleCount ? _temper[participant] : default;

    public int TemperLevelOf(int participant, TemperStat stat) { lock (_gate) return _temperLevel[Slot(participant, stat)]; }

    public ushort MaximumLifeOf(int participant) { lock (_gate) return _maximum[participant]; }

    /// <summary>What the participant's temper adds to a stat now: level × gain.</summary>
    private int TemperBonus(int participant, TemperStat stat) =>
        participant is < 0 or >= ArenaBattleCodec.RoleCount ? 0 : _temperLevel[Slot(participant, stat)] * TemperOf(participant).GainOf(stat);

    private ushort TemperedMaximum(int participant) =>
        (ushort)Math.Min(0x640, (_baseMaximum[participant] + TemperBonus(participant, TemperStat.Life)) * LifeFactor(participant));

    /// <summary>The starting levels, the Life maximum and Life.</summary>
    private void SeedTemper()
    {
        foreach (var participant in Participants)
        {
            var index = participant.Index;
            _baseMaximum[index] = _maximum[index];
            var temper = _temper[index] = participant.Loadout?.Temper ?? default;
            if (temper.IsEmpty)
                continue;
            foreach (var stat in Enum.GetValues<TemperStat>())
                _temperLevel[Slot(index, stat)] = (byte)FlaskRingMirror.StartingLevel(temper.CapOf(stat), StartingTemperMode,
                    ArenaBattleCodec.ConfrontMeleeType, 0);
            _maximum[index] = TemperedMaximum(index);
            _health[index] = _maximum[index];
            ConsoleLog.Info($"Arena match {Id}: p{index} weapon {participant.WeaponId} temper " +
                $"[{Convert.ToHexString(temper.ToArray())}] (caps Life {temper.LifeCap} Musou {temper.MusouCap} Attack " +
                $"{temper.AttackCap} Damage {temper.DamageCap} Defense {temper.DefenseCap}; gains {temper.LifeGain}/" +
                $"{temper.MusouGain}/{temper.AttackGain}/{temper.DamageGain}/{temper.DefenseGain}); starting levels " +
                $"{string.Join("/", Enum.GetValues<TemperStat>().Select(stat => _temperLevel[Slot(index, stat)]))}, Life {_maximum[index]}.");
        }
    }

    /// <summary>A bootstrap of the seat starts the stat levels again.</summary>
    private void RestartTemperLevels(int participant)
    {
        var temper = TemperOf(participant);
        var musouBefore = _temperLevel[Slot(participant, TemperStat.Musou)];
        foreach (var stat in Enum.GetValues<TemperStat>())
            _temperLevel[Slot(participant, stat)] = temper.IsEmpty ? (byte)0 : (byte)FlaskRingMirror.StartingLevel(temper.CapOf(stat),
                StartingTemperMode, ArenaBattleCodec.ConfrontMeleeType, 0);
        _maximum[participant] = TemperedMaximum(participant);
        if (_health[participant] > _maximum[participant])
            _health[participant] = _maximum[participant];
        var musouAfter = _temperLevel[Slot(participant, TemperStat.Musou)];
        if (_seats[participant]?.Musou is { } gauge)
        {
            gauge.MusouUpgrades = musouAfter;
            gauge.RaiseMaximumBy((musouAfter - musouBefore) * temper.MusouGain);
        }
    }

    /// <summary>The gauge's maximum and its Musou level at the start.</summary>
    private void SeedTemperMusou(int participant, BattleMusouGauge? gauge)
    {
        if (gauge is null)
            return;
        gauge.MusouUpgrades = _temperLevel[Slot(participant, TemperStat.Musou)];
        gauge.RaiseMaximumBy(TemperBonus(participant, TemperStat.Musou));
    }

    /// <summary>What the participant's client resolves at its own flask count.</summary>
    private byte RingTypeAtCount(int participant, ArenaParticipant player)
    {
        if (LuckRandom) return LuckTypeAtCount(participant, participant, player, own: true);
        var classTwentyOne = ClassTwentyOneRunning();
        return FlaskRingMirror.TypeAtCount(new FlaskRingState(CampaignFlaskRing.LayoutOf(player.WeaponId), _flasks[participant],
            _flaskColour[participant], _attackLevel[participant], TemperOf(participant), Rules.Mode,
            ArenaBattleCodec.ConfrontMeleeType, 0, ConfigurationFlags, player.Loadout?.SpecialItemId ?? 0,
            FlaskRingMirror.AdvanceSelectorUnset, classTwentyOne));
    }

    /// <summary>False, with the ring kept, when the client refuses the stat level (at the cap or at 5).</summary>
    private bool AcceptTemper(int participant, byte type)
    {
        if (type is < 10 or > 14)
            return true;
        var stat = (TemperStat)type;
        var level = _temperLevel[Slot(participant, stat)];
        if (!FlaskRingMirror.RefusesLevel(TemperOf(participant).CapOf(stat), level))
            return true;
        ConsoleLog.Info($"Arena match {Id}: p{participant} pressed the Flask Upgrade key at {stat} level {level} (the cap " +
            $"{TemperOf(participant).CapOf(stat)}): the client keeps its ring, so does the server ({_flasks[participant]} flasks).");
        return false;
    }

    /// <summary>A stat level the client applied: Life and Musou grow on every client, so the server's copies grow too.</summary>
    private void ApplyTemper(int participant, byte type)
    {
        if (type is < 10 or > 14)
            return;
        var stat = (TemperStat)type;
        _temperLevel[Slot(participant, stat)]++;
        var gain = TemperOf(participant).GainOf(stat);
        switch (stat)
        {
            case TemperStat.Life:
                _maximum[participant] = TemperedMaximum(participant);
                if ((ConfigurationFlags & NoLifeGain) == 0)
                    _health[participant] = (ushort)Math.Min(_maximum[participant], _health[participant] + gain);
                break;
            case TemperStat.Musou when _seats[participant]?.Musou is { } gauge:
                gauge.MusouUpgrades = _temperLevel[Slot(participant, stat)];
                gauge.RaiseMaximumBy(gain);
                if ((ConfigurationFlags & NoMusouGain) == 0)
                    gauge.AddUpgrade(gain);
                break;
        }
        ConsoleLog.Info($"Arena match {Id}: p{participant} {stat} upgrade level {_temperLevel[Slot(participant, stat)]}/" +
            $"{TemperOf(participant).CapOf(stat)} (+{gain} a level): Life {_health[participant]}/{_maximum[participant]}" +
            $"{(_seats[participant]?.Musou is { } shown ? $", Musou {shown.Value}/{shown.Maximum}" : "")}.");
    }

    private void TemperAfterFall(int participant)
    {
        var musouBefore = _temperLevel[Slot(participant, TemperStat.Musou)];
        foreach (var stat in Enum.GetValues<TemperStat>())
        {
            ref var level = ref _temperLevel[Slot(participant, stat)];
            level = (byte)FlaskRingMirror.LevelAfterWithdrawal(level, Rules.RetreatPowerup);
        }
        _maximum[participant] = TemperedMaximum(participant);
        var musouAfter = _temperLevel[Slot(participant, TemperStat.Musou)];
        if (musouAfter != musouBefore && _seats[participant]?.Musou is { } gauge)
        {
            gauge.MusouUpgrades = musouAfter;
            gauge.RaiseMaximumBy((musouAfter - musouBefore) * TemperOf(participant).MusouGain);
        }
    }
}
