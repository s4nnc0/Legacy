using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle.Scenario;

internal sealed partial class QuestMissionRuntime
{
    private bool[] _cityTaken = [];
    private bool[] _cityGarrisonOut = [];
    private int[] _cityGarrisonFallen = [];
    private byte[] _cityMeter = [];
    private bool _cityTakenTextSent;

    /// <summary>The state of the layout's bases whose garrisons come out (quest 1: the four Troops bases).</summary>
    private void CityBaseState(CityQuestCapf.Layout layout)
    {
        _cityTaken = new bool[layout.Bases.Length];
        _cityGarrisonOut = new bool[layout.Bases.Length];
        _cityGarrisonFallen = new int[layout.Bases.Length];
        _cityMeter = new byte[layout.Bases.Length];
    }

    /// <summary>The arrows of each base's meter last sent (event 17).</summary>
    internal IReadOnlyList<byte> CityMeters => _cityMeter;

    private void CityGarrisonFell(int index, CityQuestCapf.Row unit, bool leader, int sequence, List<byte[]> packets)
    {
        var item = _cityLayout!.Bases[index];
        var member = Array.IndexOf(item.Garrison, unit);
        if (member < 0 || !QuestBaseCapture.TryOf(item.Type, out var rule))
            return;
        var role = QuestBaseCapture.RoleOf(item.Type, member);
        var counted = rule.Kind switch
        {
            QuestBaseCapture.Counts.KeyUnits => leader && rule.Counts(role),
            QuestBaseCapture.Counts.Troops => rule.Counts(role),
            _ => false,
        };
        if (!counted)
            return;
        var fallen = ++_cityGarrisonFallen[index];
        if (rule.Falls(fallen))
        {
            CityBaseFalls(index, sequence, packets);
            return;
        }
        var meter = rule.Meter(fallen);
        if (meter == _cityMeter[index])
            return;
        _cityMeter[index] = meter;
        packets.Add(QuestBattleCodec.BuildBaseMeter(sequence, item.Place, meter));
    }

    /// <summary>
    /// Whether a garrison squad of base <paramref name="index"/> comes back after its leader fell: by its type's rule, while the base
    /// stands.
    /// </summary>
    private bool CityGarrisonReturns(int index) =>
        !_cityTaken[index] && QuestBaseCapture.TryOf(_cityLayout!.Bases[index].Type, out var rule) && rule.SquadsReturn;

    /// <summary>The bases taken (by index of the layout's <see cref="CityQuestCapf.Layout.Bases"/>).</summary>
    internal IReadOnlyList<bool> CityBasesTaken => _cityTaken;

    /// <summary>The garrisons out on the field (by index).</summary>
    internal IReadOnlyList<bool> CityGarrisonsOut => _cityGarrisonOut;

    /// <summary>The garrison bodies fallen toward each base's fall (by index).</summary>
    internal IReadOnlyList<int> CityGarrisonFallen => _cityGarrisonFallen;

    /// <summary>Groups sent off the field for nearer ones (event 33 without a K.O.).</summary>
    internal int CitySentOff { get; private set; }

    /// <summary>The player's place in CAPF units: the last reported (action units / 50), else the start.</summary>
    private (int X, int Z) CityPlayerPlace => _placed[TutorialStageCodec.PlayerRole]
        ? (_placeX[TutorialStageCodec.PlayerRole] / QuestBattleCodec.WorldPerCapf, _placeZ[TutorialStageCodec.PlayerRole] / QuestBattleCodec.WorldPerCapf)
        : (CityPlayer.X, CityPlayer.Z);

    private static int CitySquared(int x, int z, (int X, int Z) from) => (x - from.X) * (x - from.X) + (z - from.Z) * (z - from.Z);

    /// <summary>The garrisons the player came near: their units wait to take the field.</summary>
    private bool CityArmGarrisons()
    {
        var place = CityPlayerPlace;
        var armed = false;
        for (var index = 0; index < _cityLayout!.Bases.Length; index++)
        {
            var item = _cityLayout.Bases[index];
            if (_cityGarrisonOut[index] || _cityTaken[index] ||
                CitySquared(item.CentreX, item.CentreZ, place) > CityQuestCapf.GarrisonNear * CityQuestCapf.GarrisonNear)
                continue;
            _cityGarrisonOut[index] = true;
            _cityPending.AddRange(item.Garrison);
            armed = true;
            ConsoleLog.Info($"Battle quest {_battle.Task} (retail): the player at ({place.X}, {place.Z}) near base {item.Place}: its garrison of " +
                $"{item.Garrison.Length} units takes the field.");
        }
        return armed;
    }

    /// <summary>The base <paramref name="index"/> falls to the player.</summary>
    private void CityBaseFalls(int index, int sequence, List<byte[]> packets)
    {
        var item = _cityLayout!.Bases[index];
        _cityTaken[index] = true;
        _cityMeter[index] = 0;
        packets.Add(CampaignBattleCodec.BuildBaseState(sequence, item.Place, CityQuestCapf.TakenState, CityPlayer.Object, 0));
        // The old garrison leaves with the base: event 33 for every role it holds.
        var garrison = item.Garrison.Select(unit => unit.Object).ToHashSet();
        for (byte role = FirstEnemyRole; role <= LastEnemyRole; role++)
            if (_roleState[role] != RoleFree && garrison.Contains(_objectOf[role]))
                Release(sequence, packets, role);
        _cityPending.RemoveAll(row => garrison.Contains(row.Object));
        _cityReturns.RemoveAll(entry => garrison.Contains(entry.Row.Object));
        Occupied++;
        // The layout's line of the first base taken.
        if (!_cityTakenTextSent && _cityLayout.TakenText is { } taken)
        {
            _cityTakenTextSent = true;
            Text(Elapsed, QuestBattleCodec.BuildText(sequence, 0, taken, _battle), paced: true);
        }
        _cityPending.AddRange(item.Ring);
        ConsoleLog.Info($"Battle quest {_battle.Task} (retail): base {item.Place} taken at {Elapsed.TotalSeconds:0.0} s ({_cityGarrisonFallen[index]} garrison " +
            $"bodies, {CityReserves} reserve event(s) 8 so far): event 6 to team 0, Occupy {Occupied}, its {item.Ring.Length} squads around it wait.");
    }

    /// <summary>The waiting groups, nearest the player first; true when one took the field.</summary>
    private bool CityFieldWaiting(int sequence, List<byte[]> packets)
    {
        var place = CityPlayerPlace;
        _cityPending.Sort((left, right) => CitySquared(left.X, left.Z, place).CompareTo(CitySquared(right.X, right.Z, place)));
        var fielded = false;
        var keep = CityQuestCapf.KeepNear * CityQuestCapf.KeepNear;
        while (_cityPending.Count > 0)
        {
            var next = _cityPending[0];
            if (_freeRoles.Count + FallenCount() < CityQuestCapf.Members)
            {
                var distance = CitySquared(next.X, next.Z, place);
                if (distance > keep || !CitySendOff(sequence, packets, place, Math.Max(distance, keep)))
                    break;
            }
            _cityPending.RemoveAt(0);
            CityFieldOne(sequence, packets, next);
            fielded = true;
        }
        return fielded;
    }

    /// <summary>
    /// Event 33 for the five roles of the standing group farthest from the player beyond <paramref name="beyond"/> (squared CAPF units),
    /// which waits again; false when none stands that far.
    /// </summary>
    private bool CitySendOff(int sequence, List<byte[]> packets, (int X, int Z) place, int beyond)
    {
        CityQuestCapf.Row? farthest = null;
        var farthestDistance = beyond;
        foreach (var authored in _fielded)
        {
            // The officers stand where they are (quest 7: the speakers of its lines).
            if (!_cityLayout!.TryUnit(authored, out var row, out var kind, out _) || kind == CityQuestCapf.Kind.Officer || !CityStandsWhole(authored))
                continue;
            var distance = CitySquared(row.X, row.Z, place);
            if (distance > farthestDistance)
                (farthest, farthestDistance) = (row, distance);
        }
        if (farthest is not { } off)
            return false;
        for (byte role = FirstEnemyRole; role <= LastEnemyRole; role++)
            if (_roleState[role] == RoleFielded && _objectOf[role] == off.Object)
                Release(sequence, packets, role);
        _cityPending.Add(off);
        CitySentOff++;
        return true;
    }

    /// <summary>The events 8 sent before a garrison squad's event 15.</summary>
    internal int CityReserves { get; private set; }

    private void CityReserveBefore(int sequence, List<byte[]> packets, CityQuestCapf.Row row)
    {
        if (!_cityLayout!.TryUnit(row.Object, out _, out var kind, out var troopsBase) || kind != CityQuestCapf.Kind.Garrison)
            return;
        var item = _cityLayout.Bases[troopsBase];
        if (item.Type != 2)
            return;
        packets.Add(QuestBattleCodec.BuildBaseReserve(sequence, item.Place,
            QuestTroopReserve.Of(_cityGarrisonFallen[troopsBase], CityGarrisonStanding(item), CityQuestCapf.Members)));
        CityReserves++;
    }

    /// <summary>The bodies of <paramref name="item"/>'s garrison standing on the field now.</summary>
    private int CityGarrisonStanding(CityQuestCapf.TroopsBase item)
    {
        var standing = 0;
        for (var role = FirstEnemyRole; role <= LastEnemyRole; role++)
            if (_roleState[role] == RoleFielded && Array.Exists(item.Garrison, unit => unit.Object == _objectOf[role]))
                standing++;
        return standing;
    }

    /// <summary>
    /// Whether all five bodies of <paramref name="authored"/> stand (a group being fought or fallen in part is never sent off).
    /// </summary>
    private bool CityStandsWhole(ushort authored)
    {
        var standing = 0;
        for (var role = FirstEnemyRole; role <= LastEnemyRole; role++)
            if (_objectOf[role] == authored && _roleState[role] != RoleFree)
            {
                if (_roleState[role] != RoleFielded)
                    return false;
                standing++;
            }
        return standing == CityQuestCapf.Members;
    }
}
