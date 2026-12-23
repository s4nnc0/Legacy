using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle.Scenario;

/// <summary>
/// The Flask Upgrade of a quest battle under <see cref="Configuration.ProgressionTestingRule.Retail"/>: client event 1 (the [I] key, no
/// body) is answered with S2C event 1 {participant 0, type}, and the type must be the client's own at its flask count.
/// </summary>
internal sealed partial class QuestMissionRuntime
{
    /// <summary>At most this many lines of Flask Upgrades a battle.</summary>
    internal const int FlaskTraceLines = 40;

    /// <summary>The level type 7 (Combo) and type 5 reach at most.</summary>
    internal const int UpgradeLevelCap = 3;

    private readonly int[] _statLevels = new int[5];
    private WeaponTemperRecord _flaskTemper;
    private int _flaskLayout;
    private byte _flaskMode, _flaskRetreat;
    private ushort _flaskSpecial;
    private uint _flaskFlags;
    private bool _flaskRingKnown;
    private int _comboLevel, _typeFiveLevel, _musouRaised, _flaskLines;

    /// <summary>Whether the ring's data came with the 02:06 (a layout for the weapon).</summary>
    internal bool FlaskRingKnown => _flaskRingKnown;

    /// <summary>The Combo Upgrade level the client holds.</summary>
    internal int ComboLevel => _comboLevel;

    /// <summary>Whether a Combo Upgrade reached level 3 in this battle (the condition of the goal with the 200 K.O.s).</summary>
    internal bool LevelThreeReached { get; private set; }

    /// <summary>The type 5 (Lieutenant) level the client holds.</summary>
    internal int TypeFiveLevel => _typeFiveLevel;

    /// <summary>The applied Flask Upgrades (event 1 sent) and the ones the client would refuse (none sent).</summary>
    internal int FlaskUpgradesApplied { get; private set; }
    internal int FlaskUpgradesRefused { get; private set; }

    /// <summary>The last type sent with event 1; 0 before any.</summary>
    internal byte LastFlaskType { get; private set; }

    /// <summary>The battle's level of a temper stat (Life, Musou, Attack, Damage, Defense).</summary>
    internal int StatLevelOf(TemperStat stat) => stat is >= TemperStat.Life and <= TemperStat.Defense ? _statLevels[stat - TemperStat.Life] : 0;

    /// <summary>
    /// The ring's data from the 02:06 the client got: the weapon's layout, the eleven temper bytes, the mode, wire 38, the special item.
    /// </summary>
    internal void UseFlaskRing(int layout, WeaponTemperRecord temper, byte mode, byte retreatPowerup, ushort specialItem, byte equippedItemsWire)
    {
        _flaskLayout = layout;
        _flaskTemper = temper;
        _flaskMode = mode;
        _flaskRetreat = retreatPowerup;
        _flaskSpecial = specialItem;
        _flaskFlags = RetailItemEffects.SpecialEffectsOn(equippedItemsWire) ? 0u : FlaskRingMirror.SpecialItemsOff;
        _flaskRingKnown = layout > 0;
        // The special item of the player's record at the start.
        var (startFlasks, comboOne) = (0, false);
        if (specialItem != 0 && RetailItemEffects.SpecialEffectsOn(equippedItemsWire))
            (startFlasks, comboOne, _) = BattleStartItems.Of(specialItem);
        if (startFlasks > 0)
            _items.StartRing(startFlasks);
        if (comboOne)
            _comboLevel = Math.Max(_comboLevel, 1);
        ConsoleLog.Info($"{_retailTag} quest {_battle.Task} flask ring (retail): layout {layout}, temper record {Convert.ToHexString(temper.ToArray())}, " +
            $"mode {mode}, Retreat Powerup {retreatPowerup}, special item {specialItem}" +
            (startFlasks > 0 || comboOne ? $" (at the start {startFlasks} flask(s) on the ring{(comboOne ? ", Combo Upgrade level 1" : "")})" : "") +
            (_flaskRingKnown ? "; positions 1..7 " + string.Join(" ", Enumerable.Range(1, 7).Select(count => RingType(count, 0))) + " (colour 0)" : "; no layout: the [I] key gets no answer") + ".");
    }

    internal byte RingType(int count, int colour) => FlaskRingMirror.TypeAt(count, new FlaskRingState(_flaskLayout, count, colour, _comboLevel,
        _flaskTemper, _flaskMode, SpecialItem: _flaskSpecial, ConfigurationFlags: _flaskFlags));

    /// <summary>
    /// Client event 1: S2C event 1 with the client's own type when the client applies it (the type sent); 0 with nothing sent otherwise.
    /// </summary>
    internal byte TryFlaskUpgrade(int sequence, List<byte[]> packets)
    {
        var flasks = _items.Flasks;
        string? why = !_begun ? "before 02:08's answer"
            : Ending != QuestEnding.None || Terminal ? "the end began"
            : _fellAt is not null || _life[TutorialStageCodec.PlayerRole] == 0 ? "the player is down"
            : flasks == 0 ? "the ring is empty"
            : !_flaskRingKnown ? "the weapon's ring is not known"
            : null;
        if (why is not null)
        {
            FlaskTrace($"Flask Upgrade (event 1) at {flasks} flask(s): no answer ({why}).");
            return 0;
        }
        var colour = _items.FlaskColour;
        var type = RingType(flasks, colour);
        if (RefusalOf(type) is { } refused)
        {
            FlaskUpgradesRefused++;
            FlaskTrace($"Flask Upgrade (event 1) at {flasks} flask(s), colour {colour}: type {type} refused by the client ({refused}); " +
                "the ring kept, nothing sent.");
            return 0;
        }
        var before = DescribeLevels();
        switch (type)
        {
            case >= (byte)TemperStat.Life and <= (byte)TemperStat.Defense:
                var stat = (TemperStat)type;
                var level = ++_statLevels[stat - TemperStat.Life];
                // The server's damage takes the Attack and Defense levels (PveRetailSides; Life and Musou change no hit).
                TrySetTemperLevel(stat, level);
                if (stat == TemperStat.Musou && _flaskTemper.GainOf(TemperStat.Musou) is > 0 and var gain)
                {
                    _pveMusou?.RaiseUpgrade(gain);
                    _musouRaised += gain;
                }
                break;
            case FlaskRingMirror.ComboUpgrade:
                _comboLevel = Math.Min(UpgradeLevelCap, _comboLevel + 1);
                break;
            case FlaskRingMirror.LevelledUpgrade:
                _typeFiveLevel = Math.Min(UpgradeLevelCap, _typeFiveLevel + 1);
                break;
        }
        _items.EmptyRing();
        if (CountsAsUpgrade(type))
            Upgrades += flasks;
        FlaskUpgradesApplied++;
        LastFlaskType = type;
        packets.Add(CampaignBattleCodec.BuildFlaskUpgrade(sequence, 0, type));
        FlaskTrace($"Flask Upgrade (event 1) at {flasks} flask(s), colour {colour}: type {type} applied ({before} -> {DescribeLevels()}), " +
            $"Upgrades {Upgrades}{(CountsAsUpgrade(type) ? "" : " (a random timed upgrade, not counted)")}; event 1 sent.");
        // The quest ends on 200 K.O.s and Combo level 3 in either order (QuestMissionRuntime.cs, Reach): Level 3 applied once the 200th
        // K.O.
        if (type == FlaskRingMirror.ComboUpgrade && _comboLevel >= UpgradeLevelCap && !LevelThreeReached)
        {
            LevelThreeReached = true;
            // 545 has no goal of K.O.s (its end is the base taken back, QuestMissionRuntime.Bases.cs).
            if (Knockouts >= Goal && !IsBases && !IsItems)
            {
                LessonTrace($"Combo level 3 with {Knockouts} K.O.s: the goal (no Level 3 lesson, no commander).");
                Reach(QuestEnding.Goal, sequence);
                return type;
            }
        }
        // The lesson's step for the applied type (QuestMissionRuntime.Lessons.cs).
        LessonAfterUpgrade(type, sequence);
        return type;
    }

    /// <summary>Whether the Results' "Upgrades" count an applied type: every type but the random timed ones 2, 3, 4.</summary>
    internal static bool CountsAsUpgrade(byte type) => type is not (2 or 3 or 4);

    /// <summary>Why the client refuses <paramref name="type"/> at the levels held now; null when it applies it.</summary>
    private string? RefusalOf(byte type) => type switch
    {
        >= (byte)TemperStat.Life and <= (byte)TemperStat.Defense when FlaskRingMirror.RefusesLevel(_flaskTemper.CapOf((TemperStat)type),
            _statLevels[type - (byte)TemperStat.Life]) => $"level {_statLevels[type - (byte)TemperStat.Life]} of cap {_flaskTemper.CapOf((TemperStat)type)}",
        FlaskRingMirror.ComboUpgrade when _comboLevel >= UpgradeLevelCap => $"Combo level {_comboLevel}",
        FlaskRingMirror.LevelledUpgrade when _typeFiveLevel >= UpgradeLevelCap => $"type 5 level {_typeFiveLevel}",
        0 or FlaskRingMirror.UnknownPosition => "no type at the count",
        _ => null,
    };

    /// <summary>The player's return (event 28).</summary>
    private void FlaskLevelsAfterReturn()
    {
        if (!_flaskRingKnown)
            return;
        var before = DescribeLevels();
        _comboLevel = FlaskRingMirror.LevelAfterWithdrawal(_comboLevel, _flaskRetreat);
        _typeFiveLevel = FlaskRingMirror.LevelAfterWithdrawal(_typeFiveLevel, _flaskRetreat);
        for (var index = 0; index < _statLevels.Length; index++)
        {
            var stat = (TemperStat)((int)TemperStat.Life + index);
            var after = FlaskRingMirror.LevelAfterWithdrawal(_statLevels[index], _flaskRetreat);
            if (stat == TemperStat.Musou && after < _statLevels[index] && _flaskTemper.GainOf(TemperStat.Musou) is > 0 and var gain)
            {
                var lowered = Math.Min(_musouRaised, gain * (_statLevels[index] - after));
                _pveMusou?.LowerUpgrade(lowered, _statLevels[index] - after);
                _musouRaised -= lowered;
            }
            _statLevels[index] = after;
            TrySetTemperLevel(stat, after);
        }
        if (before != DescribeLevels())
            FlaskTrace($"the player's return: levels {before} -> {DescribeLevels()} (Retreat Powerup {_flaskRetreat}); the ring keeps " +
                $"{_items.Flasks} flask(s).");
    }

    private string DescribeLevels() =>
        $"Combo {_comboLevel}, type 5 {_typeFiveLevel}, Life {_statLevels[0]}, Musou {_statLevels[1]}, Attack {_statLevels[2]}, " +
        $"Damage {_statLevels[3]}, Defense {_statLevels[4]}";

    private void FlaskTrace(string text)
    {
        if (_flaskLines >= FlaskTraceLines)
            return;
        _flaskLines++;
        ConsoleLog.Info($"{_retailTag} quest {_battle.Task} {text}");
    }
}
