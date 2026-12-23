using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle.Scenario;

/// <summary>
/// The target bases of an Instructor's Courtyard quest by their type under <see cref="Configuration.ProgressionTestingRule.Retail"/>.
/// </summary>
internal sealed partial class QuestMissionRuntime
{
    private int[] _courtyardFallen = [];
    private byte[] _courtyardMeter = [];
    private bool[] _courtyardEntered = [];
    private int _courtyardEntries;
    private bool _courtyardKeyFell;

    /// <summary>The bodies counted toward each target base's fall (by index of the battle's targets).</summary>
    internal IReadOnlyList<int> CourtyardFallen => _courtyardFallen;

    /// <summary>The arrows of each target base's meter last sent (event 17).</summary>
    internal IReadOnlyList<byte> CourtyardMeters => _courtyardMeter;

    /// <summary>The target bases the player came inside (by index).</summary>
    internal IReadOnlyList<bool> CourtyardEntered => _courtyardEntered;

    /// <summary>The events 8 sent before a Troops base squad's event 15.</summary>
    internal int CourtyardReserves { get; private set; }

    private void CourtyardTargetState(CourtyardQuestCapf.Battle courtyard)
    {
        _courtyardFallen = new int[courtyard.Targets.Length];
        _courtyardMeter = new byte[courtyard.Targets.Length];
        _courtyardEntered = new bool[courtyard.Targets.Length];
    }

    private void CourtyardGarrisonFell(int index, CourtyardQuestCapf.Unit unit, int member, bool leader, int sequence, List<byte[]> packets)
    {
        var item = _courtyard!.Targets[index];
        if (_courtyardTaken[index] || !QuestBaseCapture.TryOf(item.Type, out var rule))
            return;
        var role = QuestBaseCapture.RoleOf(item.Type, member);
        var counted = rule.Kind switch
        {
            QuestBaseCapture.Counts.KeyUnits => leader && rule.Counts(role),
            QuestBaseCapture.Counts.Troops => rule.Counts(role),
            _ => false,
        };
        if (counted)
        {
            var fallen = ++_courtyardFallen[index];
            var firstKey = rule.Kind == QuestBaseCapture.Counts.KeyUnits && !_courtyardKeyFell;
            _courtyardKeyFell |= firstKey;
            if (rule.Falls(fallen))
            {
                CourtyardBaseFalls(index, sequence, packets);
                CourtyardFirstKeyFall(firstKey, sequence, packets);
                return;
            }
            var meter = rule.Meter(fallen);
            if (meter != _courtyardMeter[index])
            {
                _courtyardMeter[index] = meter;
                packets.Add(QuestBattleCodec.BuildBaseMeter(sequence, item.Place, meter));
            }
            CourtyardFirstKeyFall(firstKey, sequence, packets);
        }
        if (leader && rule.SquadsReturn)
            _courtyardReturns.Add((Elapsed + SquadReturn, unit));
    }

    /// <summary>A line at the moment of its trigger, ahead of the lines that wait.</summary>
    private void CourtyardFirstKeyFall(bool firstKey, int sequence, List<byte[]> packets)
    {
        if (!firstKey)
            return;
        foreach (var line in _courtyard!.Texts.FirstKeyFall)
            CourtyardSayNow(sequence, line, packets);
    }

    private void CourtyardSayNow(int sequence, ushort line, List<byte[]> packets)
    {
        packets.Add(QuestBattleCodec.BuildText(sequence, 0, line, _battle));
        _textFree = (_textFree > Elapsed ? _textFree : Elapsed) + TextTime;
    }

    /// <summary>The bodies of Troops target <paramref name="index"/>'s garrison standing on the field now.</summary>
    private int CourtyardGarrisonStanding(int index)
    {
        var garrison = _courtyard!.Targets[index].Garrison;
        var standing = 0;
        for (var role = FirstEnemyRole; role <= LastEnemyRole; role++)
            if (_roleState[role] == RoleFielded && Array.Exists(garrison, unit => unit.Object == _objectOf[role]))
                standing++;
        return standing;
    }

    /// <summary>
    /// Before event 15 on a squad of a Troops target's garrison: event 8 with the base's reserve (at least the group, at most 100).
    /// </summary>
    private void CourtyardReserveBefore(int sequence, List<byte[]> packets, CourtyardQuestCapf.Unit unit)
    {
        if (!TryCourtyardUnit(unit.Object, out _, out var index, out _) || index < 0)
            return;
        var item = _courtyard!.Targets[index];
        if (!QuestBaseCapture.TryOf(item.Type, out var rule) || rule.Kind != QuestBaseCapture.Counts.Troops)
            return;
        // The one rule of the city and the Courtyard (QuestTroopReserve.cs): the quota less the counted and the standing.
        var reserve = QuestTroopReserve.Of(_courtyardFallen[index], CourtyardGarrisonStanding(index), unit.Bodies);
        packets.Add(QuestBattleCodec.BuildBaseReserve(sequence, item.Place, reserve));
        CourtyardReserves++;
    }

    /// <summary>
    /// The player's first report inside a target's walls (not yet taken): the way's lines at the first such entry, the second's at another,
    /// then the base's element lines.
    /// </summary>
    private void CourtyardEntries(int sequence, TimeSpan now)
    {
        if (!_placed[TutorialStageCodec.PlayerRole])
            return;
        var courtyard = _courtyard!;
        var place = CourtyardPlayerPlace;
        for (var index = 0; index < courtyard.Targets.Length; index++)
        {
            var item = courtyard.Targets[index];
            if (_courtyardEntered[index] || _courtyardTaken[index] || !item.Inside(place.X, place.Z))
                continue;
            _courtyardEntered[index] = true;
            var first = _courtyardEntries++ == 0;
            var way = first ? courtyard.Texts.FirstEntry : courtyard.Texts.SecondEntry;
            // 170: nothing inside the second target.
            ushort[] said = !first && courtyard.Texts.SilentSecondEntry ? [] : [.. way, .. item.Attribute];
            foreach (var line in said)
                Text(now, QuestBattleCodec.BuildText(sequence, 0, line, _battle), paced: true);
            ConsoleLog.Info($"Battle quest {_battle.Task} (retail): the player inside base {item.Place} at ({place.X}, {place.Z}): " +
                (said.Length == 0 ? "no line." : $"T{_battle.TextTable}#{string.Join(", #", said)}."));
        }
    }
}
