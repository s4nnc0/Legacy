using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

/// <summary>The two upgrade levels the client caps itself: type 7, the Combo Upgrade, and type 5, each at most 3.</summary>
public sealed partial class ArenaMatch
{
    public const int UpgradeLevelCap = 3;
    public const byte ComboUpgradeType = 7;
    public const byte LevelledUpgradeType = 5;

    private readonly int[] _typeFiveLevel = new int[ArenaBattleCodec.RoleCount];
    private readonly bool[] _upgradeLevelsSeeded = new bool[ArenaBattleCodec.RoleCount];

    /// <summary>The levels of types 7 and 5 a participant starts a battle of this mode with.</summary>
    internal static int StartingUpgradeLevel(byte mode) =>
        mode is ArenaBattleCodec.ArenaMode or (byte)(ArenaBattleCodec.ArenaMode + 1) ? UpgradeLevelCap : 0;

    /// <summary>True when the client refuses the type at these levels, keeping its ring.</summary>
    internal static bool ClientRefusesUpgrade(byte type, int comboLevel, int typeFiveLevel) =>
        type == ComboUpgradeType && comboLevel >= UpgradeLevelCap || type == LevelledUpgradeType && typeFiveLevel >= UpgradeLevelCap;

    private void SeedUpgradeLevels(int participant)
    {
        if (_upgradeLevelsSeeded[participant]) return;
        _upgradeLevelsSeeded[participant] = true;
        _attackLevel[participant] = _typeFiveLevel[participant] = StartingUpgradeLevel(StartingTemperMode);
    }

    /// <summary>The Advanced Upgrade's timer: 0x708 ticks.</summary>
    public static readonly TimeSpan AdvanceTimer = TimeSpan.FromSeconds(0x708 / 60.0);

    /// <summary>The Advanced Upgrade type that also makes the player immune to elements.</summary>
    public const byte ImmunityAdvanceType = 30;

    private readonly DateTimeOffset[] _speedUpUntil = new DateTimeOffset[ArenaBattleCodec.RoleCount];
    private readonly DateTimeOffset[] _advanceUntil = new DateTimeOffset[ArenaBattleCodec.RoleCount];
    private readonly byte[] _advanceType = new byte[ArenaBattleCodec.RoleCount];

    private void ClearFallenStates(int participant, Dictionary<long, List<byte[]>> outbound)
    {
        _speedUpUntil[participant] = default;
        _advanceUntil[participant] = default;
        TemperAfterFall(participant);
        if (Rules.RetreatPowerup == 0)
        {
            _attackLevel[participant] = _typeFiveLevel[participant] = 0;
            for (var viewer = 0; viewer < Views; viewer++)
                _seenCombo[View(viewer, participant)] = 0;
        }
        ClearSkills(participant);
        if (LieutenantBuffsOn) BuffsFell(participant, outbound);
        _seats[participant]?.Musou?.StopCharge();
        EndGuard(participant, "fell", outbound);
    }

    /// <summary>The ticks one flask of the ring gives a timed upgrade: 0x12C.</summary>
    public static readonly TimeSpan FlaskTimerPerFlask = TimeSpan.FromSeconds(0x12C / 60.0);

    /// <summary>Types 2..4 of an untempered position (2 + the flask colour, <see cref="CampaignFlaskRing.TypeAt"/>).</summary>
    private void ApplyFlaskTimer(int participant, byte type, int flasks)
    {
        var now = _clock();
        if (type is 9 or >= 15 and <= 62)
        {
            // An Advanced Upgrade.
            _advanceUntil[participant] = ExtendTimer(_advanceUntil[participant], now, AdvanceTimer + ItemTimerBonus(participant));
            _advanceType[participant] = type;
            if (type == LifeTwiceAdvance)
                DoubleLife(participant);
            return;
        }
        if (type == 4 && flasks > 0)
        {
            _speedUpUntil[participant] = ExtendTimer(_speedUpUntil[participant], now, FlaskTimerPerFlask * flasks + ItemTimerBonus(participant));
            return;
        }
        if (type is not (2 or 3) || flasks <= 0)
            return;
        ref var until = ref (type == 2 ? ref _attackUpUntil[participant] : ref _defenseUpUntil[participant]);
        until = ExtendTimer(until, now, FlaskTimerPerFlask * flasks + ItemTimerBonus(participant));
        ConsoleLog.Info($"Arena match {Id}: p{participant} {(type == 2 ? "attack" : "defense")} ×2 from {flasks} flask(s) for " +
            $"{(until - now).TotalSeconds:0.#} s.");
    }

    internal static DateTimeOffset ExtendTimer(DateTimeOffset until, DateTimeOffset now, TimeSpan add)
    {
        var extended = (until > now ? until : now) + add;
        return extended - now > ItemTimerCap ? now + ItemTimerCap : extended;
    }

    /// <summary>False, with the ring kept, when the client would refuse the type; otherwise raises type 5's level.</summary>
    private bool AcceptUpgrade(int participant, byte type)
    {
        if (ClientRefusesUpgrade(type, _attackLevel[participant], _typeFiveLevel[participant]))
        {
            ConsoleLog.Info($"Arena match {Id}: p{participant} pressed the Flask Upgrade key at type {type}, level " +
                $"{(type == ComboUpgradeType ? _attackLevel[participant] : _typeFiveLevel[participant])} (the cap): the client " +
                $"keeps its ring, so does the server ({_flasks[participant]} flasks).");
            return false;
        }
        if (type == LevelledUpgradeType)
            _typeFiveLevel[participant] = Math.Min(UpgradeLevelCap, _typeFiveLevel[participant] + 1);
        return true;
    }
}
