using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle.Scenario;

internal sealed partial class QuestMissionRuntime
{
    private CourtyardQuestCapf.Battle? _courtyard;
    private readonly List<(TimeSpan Due, CourtyardQuestCapf.Unit Unit)> _courtyardReturns = [];
    private readonly List<CourtyardQuestCapf.Unit> _courtyardPending = [];
    private bool[] _courtyardTaken = [];
    private bool[] _courtyardGarrisonOut = [];
    private int _courtyardHint;
    private Dictionary<ushort, (CourtyardQuestCapf.Unit Unit, int Target, int Member)>? _courtyardUnits;

    /// <summary>Whether this is a Courtyard quest's battle (set from the row at the start, under retail only).</summary>
    internal bool IsCourtyard => _courtyard is not null;

    /// <summary>The Courtyard battle of this runtime, or null.</summary>
    internal CourtyardQuestCapf.Battle? Courtyard => _courtyard;

    /// <summary>The target bases taken (by index of the battle's targets).</summary>
    internal IReadOnlyList<bool> CourtyardTaken => _courtyardTaken;

    /// <summary>The target bases whose garrison came out (by index).</summary>
    internal IReadOnlyList<bool> CourtyardGarrisonsOut => _courtyardGarrisonOut;

    /// <summary>The squads waiting to come back (their leaders fell) and the groups waiting for five free roles.</summary>
    internal (int Returning, int Pending) CourtyardSquads => (_courtyardReturns.Count, _courtyardPending.Count);

    /// <summary>Groups sent off the field for nearer ones (event 33 without a K.O.).</summary>
    internal int CourtyardSentOff { get; private set; }

    /// <summary>The constructor's part: a row of <see cref="CourtyardQuestCapf"/> under retail makes this a Courtyard battle.</summary>
    private bool UseCourtyard(Game.Scenario.QuestBattleTable.Row battle)
    {
        if (!Configuration.ProgressionRules.Retail || !CourtyardQuestCapf.TryOf(battle, out var courtyard))
            return false;
        _courtyard = courtyard;
        _courtyardTaken = new bool[courtyard.Targets.Length];
        _courtyardGarrisonOut = new bool[courtyard.Targets.Length];
        CourtyardTargetState(courtyard);
        // The towers of its tower bases, each at 300 (QuestMissionRuntime.CourtyardTowers.cs); none for a battle without one.
        CourtyardTowerState(courtyard);
        _courtyardUnits = [];
        foreach (var squad in courtyard.Squads)
            _courtyardUnits.Add(squad.Object, (squad, -1, -1));
        for (var target = 0; target < courtyard.Targets.Length; target++)
            for (var member = 0; member < courtyard.Targets[target].Garrison.Length; member++)
                _courtyardUnits.Add(courtyard.Targets[target].Garrison[member].Object, (courtyard.Targets[target].Garrison[member], target, member));
        return true;
    }

    /// <summary>The grade of the end: by the targets taken once the time is up, 0 while it runs and for a failure.</summary>
    private byte CourtyardEvaluation => Ending == QuestEnding.None || _courtyard is null ? (byte)0 : _courtyard.GradeOf(Occupied);

    /// <summary>The unit of <paramref name="authored"/> in this battle, its target base (−1 for a squad) and its garrison member.</summary>
    internal bool TryCourtyardUnit(ushort authored, out CourtyardQuestCapf.Unit unit, out int target, out int member)
    {
        if (_courtyardUnits is not null && _courtyardUnits.TryGetValue(authored, out var found))
        {
            (unit, target, member) = found;
            return true;
        }
        (unit, target, member) = (default, -1, -1);
        return false;
    }

    private IReadOnlyList<byte[]> CourtyardPlayerReady(int sequence)
    {
        var courtyard = _courtyard!;
        var player = courtyard.Player;
        var packets = new List<byte[]>
        {
            QuestBattleCodec.BuildParticipantAt(sequence, 0, player.Object, TutorialStageCodec.InitialHealth, player.X, player.Z, player.Heading,
                TutorialStageCodec.PlayerRole),
            TutorialStageCodec.BuildLocalActorAuthorization(sequence),
        };
        // The enemies are team 1 (objects 256..511): its morale is the client's reset 2 for the whole battle (no command 89).
        _courtyardPending.AddRange(courtyard.Squads);
        CourtyardArmGarrisons();
        CourtyardFieldWaiting(sequence, packets);
        packets.Add(TutorialStageCodec.BuildSimulationActivation(sequence));
        Text(TimeSpan.Zero, QuestBattleCodec.BuildText(sequence, 0, courtyard.Texts.Start, _battle), paced: true);
        Text(TimeSpan.Zero, QuestBattleCodec.BuildText(sequence, 65, courtyard.Texts.Objective, _battle), paced: false);
        foreach (var line in courtyard.Texts.StartMore)
            Text(TimeSpan.Zero, QuestBattleCodec.BuildText(sequence, 0, line, _battle), paced: true);
        ConsoleLog.Info($"Battle quest {_battle.Task} (retail): the player object {player.Object} at ({player.X}, {player.Z}), {Standing} bodies of " +
            $"{courtyard.Squads.Length} squads on the field, {_courtyardPending.Count} groups waiting; T{_battle.TextTable}#{courtyard.Texts.Start} and the objective " +
            $"#{courtyard.Texts.Objective}; the end at {_battle.TimeLimitSeconds} s.");
        return packets;
    }

    /// <summary>
    /// A body of a Courtyard battle fell (its K.O. counted): a target base's fall by its rule, the squad's return after its leader.
    /// </summary>
    private void CourtyardAfterKnockout(byte target, int sequence, List<byte[]> packets)
    {
        if (!TryCourtyardUnit(_objectOf[target], out var unit, out var targetBase, out var member))
            return;
        if (targetBase >= 0)
        {
            // A garrison's body: counted toward its base by the base type's rule (QuestMissionRuntime.CourtyardBases.cs).
            CourtyardGarrisonFell(targetBase, unit, member, leader: !_member[target], sequence, packets);
            return;
        }
        if (!_member[target])
            _courtyardReturns.Add((Elapsed + SquadReturn, unit));
    }

    /// <summary>The returns, the garrisons the player came near and the hints (from <see cref="Poll"/> while the battle runs).</summary>
    private void CourtyardPoll(int sequence, TimeSpan now, List<byte[]> packets)
    {
        var courtyard = _courtyard!;
        if (Occupied == 0)
            while (_courtyardHint < courtyard.Texts.Hints.Length && now >= TimeSpan.FromSeconds(courtyard.Texts.Hints[_courtyardHint].At))
                Text(now, QuestBattleCodec.BuildText(sequence, 0, courtyard.Texts.Hints[_courtyardHint++].Text, _battle), paced: true);
        var waiting = CourtyardArmGarrisons();
        CourtyardEntries(sequence, now);
        for (var index = _courtyardReturns.Count - 1; index >= 0; index--)
        {
            if (_courtyardReturns[index].Due > now)
                continue;
            var unit = _courtyardReturns[index].Unit;
            _courtyardReturns.RemoveAt(index);
            // The group comes back whole: a member still standing leaves first (event 33, no K.O.).
            for (byte role = FirstEnemyRole; role <= LastEnemyRole; role++)
                if (_roleState[role] == RoleFielded && _objectOf[role] == unit.Object)
                    Release(sequence, packets, role);
            _courtyardPending.Add(unit);
            waiting = true;
        }
        if (!waiting && _courtyardPending.Count == 0)
            return;
        if (CourtyardFieldWaiting(sequence, packets))
            packets.Add(TutorialStageCodec.BuildSimulationActivation(sequence));
    }

    /// <summary>The next return of a squad or hint, or null.</summary>
    private TimeSpan? CourtyardNextDue
    {
        get
        {
            if (_courtyard is not { } courtyard)
                return null;
            TimeSpan? next = Occupied == 0 && _courtyardHint < courtyard.Texts.Hints.Length
                ? TimeSpan.FromSeconds(courtyard.Texts.Hints[_courtyardHint].At) : null;
            foreach (var (due, _) in _courtyardReturns)
                if (next is null || due < next)
                    next = due;
            return next;
        }
    }

    /// <summary>
    /// The end at the time limit: the success lines with a base taken, the failure lines without; the grade after the last.
    /// </summary>
    private void CourtyardReach(TimeSpan now, int sequence)
    {
        var courtyard = _courtyard!;
        _courtyardReturns.Clear();
        _courtyardPending.Clear();
        _courtyardHint = courtyard.Texts.Hints.Length;
        var lines = Occupied >= 1 ? courtyard.Texts.Success : courtyard.Texts.Failure;
        foreach (var line in lines)
            Text(now, QuestBattleCodec.BuildText(sequence, 0, line, _battle), paced: true);
        _terminalDue = now + TextTime * Math.Max(0, lines.Length - 1) + CityGradeAfterEnd;
        ConsoleLog.Info($"Battle quest {_battle.Task} (retail): the time is up at {now.TotalSeconds:0.0} s with {Occupied} base(s) taken, {Knockouts} K.O.s: " +
            $"T{_battle.TextTable}#{string.Join(", #", lines)}, grade {CourtyardEvaluation} at {(_terminalDue.Value - now).TotalSeconds:0.0} s.");
    }

    /// <summary>Where the player comes back after a fall: the start (event 28, x / 10 and z / 10).</summary>
    private byte[] CourtyardRevive(int sequence)
    {
        var player = _courtyard!.Player;
        return TutorialRetailFall.BuildRevive(sequence, (byte)(player.X / 10), (byte)(player.Z / 10), player.Heading, TutorialRetailFall.ReviveMode);
    }

    /// <summary>The player's place in CAPF units: the last reported (action units / 50), else the start.</summary>
    private (int X, int Z) CourtyardPlayerPlace => _placed[TutorialStageCodec.PlayerRole]
        ? (_placeX[TutorialStageCodec.PlayerRole] / QuestBattleCodec.WorldPerCapf, _placeZ[TutorialStageCodec.PlayerRole] / QuestBattleCodec.WorldPerCapf)
        : (_courtyard!.Player.X, _courtyard.Player.Z);

    /// <summary>The garrisons of the target bases the player came near: their units wait to take the field.</summary>
    private bool CourtyardArmGarrisons()
    {
        var courtyard = _courtyard!;
        var place = CourtyardPlayerPlace;
        var armed = false;
        for (var index = 0; index < courtyard.Targets.Length; index++)
        {
            var item = courtyard.Targets[index];
            if (_courtyardGarrisonOut[index] || _courtyardTaken[index] ||
                CitySquared(item.CentreX, item.CentreZ, place) > CourtyardQuestCapf.GarrisonNear * CourtyardQuestCapf.GarrisonNear)
                continue;
            _courtyardGarrisonOut[index] = true;
            _courtyardPending.AddRange(item.Garrison);
            // An archer group whose tower fell before the player came near never comes out (QuestMissionRuntime.CourtyardTowers.cs).
            _courtyardPending.RemoveAll(unit => _courtyardGroupsDown.Contains(unit.Object));
            armed = true;
            ConsoleLog.Info($"Battle quest {_battle.Task} (retail): the player at ({place.X}, {place.Z}) near base {item.Place}: its garrison of " +
                $"{item.Garrison.Length} units takes the field.");
        }
        return armed;
    }

    /// <summary>
    /// The target base <paramref name="index"/> falls to the player: event 17 = 8, event 6, its garrison leaves, Occupy + 1, its lines.
    /// </summary>
    private void CourtyardBaseFalls(int index, int sequence, List<byte[]> packets)
    {
        var courtyard = _courtyard!;
        var item = courtyard.Targets[index];
        _courtyardTaken[index] = true;
        packets.Add(QuestBattleCodec.BuildBaseMeter(sequence, item.Place, BaseCaptureMeter.Arrows));
        packets.Add(CampaignBattleCodec.BuildBaseState(sequence, item.Place, CityQuestCapf.TakenState, courtyard.Player.Object));
        // The old garrison leaves with the base: event 33 for every role it holds.
        var garrison = item.Garrison.Select(unit => unit.Object).ToHashSet();
        for (byte role = FirstEnemyRole; role <= LastEnemyRole; role++)
            if (_roleState[role] != RoleFree && garrison.Contains(_objectOf[role]))
                Release(sequence, packets, role);
        _courtyardPending.RemoveAll(unit => garrison.Contains(unit.Object));
        _courtyardReturns.RemoveAll(entry => garrison.Contains(entry.Unit.Object));
        Occupied++;
        var now = Elapsed;
        if (Occupied == 1)
        {
            foreach (var line in courtyard.Texts.FirstTaken)
                Text(now, QuestBattleCodec.BuildText(sequence, 0, line, _battle), paced: true);
            if (courtyard.Texts.FirstObjective is { } first)
                Text(now, QuestBattleCodec.BuildText(sequence, 65, first, _battle), paced: false);
        }
        else if (Occupied == 2)
        {
            foreach (var line in courtyard.Texts.SecondTaken)
                Text(now, QuestBattleCodec.BuildText(sequence, 0, line, _battle), paced: true);
            if (courtyard.Texts.SecondObjective is { } objective)
                Text(now, QuestBattleCodec.BuildText(sequence, 65, objective, _battle), paced: false);
        }
        ConsoleLog.Info($"Battle quest {_battle.Task} (retail): base {item.Place} taken at {now.TotalSeconds:0.0} s: event 17 = 8, event 6 to team 0, " +
            $"Occupy {Occupied}.");
    }

    /// <summary>Whether <paramref name="unit"/> is a member of a target base's garrison.</summary>
    private bool CourtyardIsGarrison(CourtyardQuestCapf.Unit unit) => TryCourtyardUnit(unit.Object, out _, out var target, out _) && target >= 0;

    /// <summary>
    /// The waiting groups, a target base's garrison first (its key body must come out once the player is near: no dead end), then the
    /// squads nearest the player.
    /// </summary>
    private bool CourtyardFieldWaiting(int sequence, List<byte[]> packets)
    {
        var place = CourtyardPlayerPlace;
        _courtyardPending.Sort((left, right) =>
        {
            var garrison = CourtyardIsGarrison(right).CompareTo(CourtyardIsGarrison(left));
            return garrison != 0 ? garrison : CitySquared(left.X, left.Z, place).CompareTo(CitySquared(right.X, right.Z, place));
        });
        var fielded = false;
        var keep = CourtyardQuestCapf.KeepNear * CourtyardQuestCapf.KeepNear;
        while (_courtyardPending.Count > 0)
        {
            var next = _courtyardPending[0];
            if (_freeRoles.Count + FallenCount() < next.Bodies)
            {
                var distance = CitySquared(next.X, next.Z, place);
                var room = CourtyardIsGarrison(next)
                    ? CourtyardSendOff(sequence, packets, place, -1)
                    : distance <= keep && CourtyardSendOff(sequence, packets, place, Math.Max(distance, keep));
                if (!room)
                    break;
            }
            if (_freeRoles.Count + FallenCount() < next.Bodies)
                break;
            _courtyardPending.RemoveAt(0);
            CourtyardFieldOne(sequence, packets, next);
            fielded = true;
        }
        return fielded;
    }

    /// <summary>
    /// Event 33 for the roles of the standing group farthest from the player beyond <paramref name="beyond"/>; false when none stands that
    /// far.
    /// </summary>
    private bool CourtyardSendOff(int sequence, List<byte[]> packets, (int X, int Z) place, int beyond)
    {
        CourtyardQuestCapf.Unit? farthest = null;
        var farthestDistance = beyond;
        foreach (var authored in _fielded)
        {
            // Only a squad is sent off; a garrison holds its base's key body.
            if (!TryCourtyardUnit(authored, out var unit, out var targetBase, out _) || targetBase >= 0 || !CourtyardStandsWhole(unit))
                continue;
            var distance = CitySquared(unit.X, unit.Z, place);
            if (distance > farthestDistance)
                (farthest, farthestDistance) = (unit, distance);
        }
        if (farthest is not { } off)
            return false;
        for (byte role = FirstEnemyRole; role <= LastEnemyRole; role++)
            if (_roleState[role] == RoleFielded && _objectOf[role] == off.Object)
                Release(sequence, packets, role);
        _courtyardPending.Add(off);
        CourtyardSentOff++;
        return true;
    }

    /// <summary>Whether every body of <paramref name="unit"/> stands (a group being fought or fallen in part is never sent off).</summary>
    private bool CourtyardStandsWhole(CourtyardQuestCapf.Unit unit)
    {
        var standing = 0;
        for (var role = FirstEnemyRole; role <= LastEnemyRole; role++)
            if (_objectOf[role] == unit.Object && _roleState[role] != RoleFree)
            {
                if (_roleState[role] != RoleFielded)
                    return false;
                standing++;
            }
        return standing == unit.Bodies;
    }

    /// <summary>
    /// A Courtyard group takes the field: event 15 only for an object fielded before in this battle, then event 29 with its roles.
    /// </summary>
    private void CourtyardFieldOne(int sequence, List<byte[]> packets, CourtyardQuestCapf.Unit unit)
    {
        if (unit.Bodies is 0 or > TutorialNpcGroupCodec.MaximumGroupSize)
            throw new InvalidOperationException($"Quest {_battle.Task}: a group of {unit.Bodies} bodies for object {unit.Object}.");
        if (_freeRoles.Count < unit.Bodies)
            ReleaseFallen(sequence, packets);
        if (_freeRoles.Count < unit.Bodies)
            throw new InvalidOperationException($"Quest {_battle.Task}: no {unit.Bodies} free roles for object {unit.Object}.");
        if (!_fielded.Add(unit.Object))
        {
            // A squad of a Troops base's garrison: event 8 with the base's reserve first.
            CourtyardReserveBefore(sequence, packets, unit);
            packets.Add(TutorialRetailWaves.BuildRearm(sequence, unit.Object));
        }
        var garrison = TryCourtyardUnit(unit.Object, out _, out var targetBase, out _) && targetBase >= 0;
        var leader = CourtyardTake(unit, member: false, garrison);
        var members = new byte[unit.Bodies - 1];
        var combined = (int)LeaderLife;
        for (var index = 0; index < members.Length; index++)
        {
            members[index] = CourtyardTake(unit, member: true, garrison);
            combined += HealthWire(members[index], MemberLife);
        }
        packets.Add(QuestBattleCodec.BuildGroupAt(sequence, unit.Object, unit.X, unit.Z, unit.Heading, members, leader, LeaderLife, checked((ushort)combined)));
    }

    private byte CourtyardTake(CourtyardQuestCapf.Unit unit, bool member, bool garrison)
    {
        var role = _freeRoles.Dequeue();
        if (_roleState[role] != RoleFree)
            throw new InvalidOperationException("A quest battle role was taken before its event 33.");
        _roleState[role] = RoleFielded;
        _member[role] = member;
        _objectOf[role] = unit.Object;
        _prototypeOf[role] = unit.Prototype;
        // The squads' leaders roll their drops as 574's phase 2; a garrison drops nothing (as 545's base captains).
        _phaseOf[role] = garrison ? QuestPhase.Garrison : QuestPhase.Troops;
        _life[role] = member ? MemberLife : LeaderLife;
        _placed[role] = false;
        _standing++;
        return role;
    }

    /// <summary>A Courtyard squad leader's drop at its reported place, else at its CAPF place (x × 50, z × 50).</summary>
    private void CourtyardDrop(byte role, byte kind, int sequence, List<byte[]> packets)
    {
        int x, z;
        if (_placed[role])
            (x, z) = (_placeX[role], _placeZ[role]);
        else
        {
            if (!TryCourtyardUnit(_objectOf[role], out var unit, out _, out _))
                return;
            (x, z) = (unit.X * QuestBattleCodec.WorldPerCapf, unit.Z * QuestBattleCodec.WorldPerCapf);
            UnplacedDrops++;
        }
        _items.TrySpawn(kind, x, z, Elapsed, sequence, packets);
    }
}
