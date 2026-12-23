using Legacy.Server.Diagnostics;
using Legacy.Server.Game.Scenario;

namespace Legacy.Server.Battle.Scenario;

internal sealed partial class QuestMissionRuntime
{
    internal const ushort CityStartFirst = 0, CityStartSecond = 1, CityStartThird = 2, CityBaseTaken = 3, CitySuccessKnockoutsText = 4,
        CitySuccessEnd = 5, CityFailEnd = 6, CityObjective = 7, CityTopKnockoutsText = 8;

    /// <summary>The 950th K.O.'s text.</summary>
    internal const ushort CityTopKnockouts = 950;

    /// <summary>The grade and 64:02 after the end's text.</summary>
    internal static readonly TimeSpan CityGradeAfterEnd = TimeSpan.FromSeconds(4);

    private CityQuestBattles.Battle? _city;
    private CityQuestCapf.Layout? _cityLayout;
    private readonly List<(TimeSpan Due, CityQuestCapf.Row Row)> _cityReturns = [];
    private readonly List<CityQuestCapf.Row> _cityPending = [];
    private bool _citySuccessSent, _cityTopSent;

    /// <summary>Whether this is a city quest's battle (set from the row at the start, under retail only).</summary>
    internal bool IsCity => _city is not null;

    /// <summary>The city quest of this battle, or null.</summary>
    internal CityQuestBattles.Battle? City => _city;

    /// <summary>The squads waiting to come back (their leaders fell) and waiting for five free roles.</summary>
    internal (int Returning, int Pending) CitySquads => (_cityReturns.Count, _cityPending.Count);

    /// <summary>The objects of the squads waiting to come back (their leaders fell).</summary>
    internal IEnumerable<ushort> CityReturningObjects => _cityReturns.Select(entry => entry.Row.Object);

    internal (bool Success, bool Top) CityTexts => (_citySuccessSent, _cityTopSent);

    /// <summary>The constructor's part: a row of <see cref="CityQuestBattles"/> under retail makes this a city battle.</summary>
    private bool UseCity(QuestBattleTable.Row battle)
    {
        if (!Configuration.ProgressionRules.Retail || !CityQuestBattles.TryOf(battle, out var city) || !CityQuestCapf.TryLayout(battle.Task, out var layout))
            return false;
        _city = city;
        _cityLayout = layout;
        CityBaseState(layout);
        return true;
    }

    /// <summary>The grade of the end: by the player's K.O.s once the time is up, 0 while it runs and for a failure.</summary>
    private byte CityEvaluation => Ending == QuestEnding.None || _city is null ? (byte)0
        // A battle that ends on an event (quest 7): the grade by the seconds left at its success, 0 for A Zhi's fall and the time limit.
        : _city.ByTimeLeft ? Ending == QuestEnding.EventSuccess ? _city.GradeOfTimeLeft(CitySecondsLeft) : (byte)0
        : _city.GradeOf(Knockouts);

    /// <summary>The player of the battle (its layout's: CAPF 168's object 2).</summary>
    private CityQuestCapf.Row CityPlayer => _cityLayout!.Player;

    private IReadOnlyList<byte[]> CityPlayerReady(int sequence)
    {
        var player = CityPlayer;
        var packets = new List<byte[]>
        {
            QuestBattleCodec.BuildParticipantAt(sequence, 0, player.Object, TutorialStageCodec.InitialHealth, player.X, player.Z, player.Heading,
                TutorialStageCodec.PlayerRole),
            TutorialStageCodec.BuildLocalActorAuthorization(sequence),
        };
        // A battle with officers (quest 7): the officers, the squads nearest first, its own start (QuestMissionRuntime.CityEvent.cs).
        if (_cityLayout!.Event is { } rules)
        {
            CityEventReady(sequence, packets, rules);
            packets.Add(TutorialStageCodec.BuildSimulationActivation(sequence));
            return packets;
        }
        // The enemies are team 1 (objects 256..511): its morale is the client's reset 2 for the whole battle (no command 89).
        foreach (var row in _cityLayout!.Opening)
            CityFieldOne(sequence, packets, row);
        packets.Add(TutorialStageCodec.BuildSimulationActivation(sequence));
        Text(TimeSpan.Zero, QuestBattleCodec.BuildText(sequence, 0, CityStartFirst, _battle), paced: true);
        Text(TimeSpan.Zero, QuestBattleCodec.BuildText(sequence, 65, CityObjective, _battle), paced: false);
        Text(TimeSpan.Zero, QuestBattleCodec.BuildText(sequence, 0, CityStartSecond, _battle), paced: true);
        Text(TimeSpan.Zero, QuestBattleCodec.BuildText(sequence, 0, CityStartThird, _battle), paced: true);
        ConsoleLog.Info($"Battle quest {_battle.Task} (retail): the player object {player.Object} at ({player.X}, {player.Z}), " +
            $"{_cityLayout.Opening.Length} squads ({Standing} bodies); the end at {_battle.TimeLimitSeconds} s.");
        return packets;
    }

    /// <summary>
    /// A body of a city squad fell (its K.O. counted): the 200th / 950th texts, a base's fall and the squad's return after its leader.
    /// </summary>
    private void CityAfterKnockout(byte target, int sequence, List<byte[]> packets)
    {
        var now = Elapsed;
        // The K.O. texts only on a battle graded by K.O.s (a battle graded by the time left has none of them).
        if (_city is { KnockoutGoal: { } goal } && Knockouts >= goal && !_citySuccessSent)
        {
            _citySuccessSent = true;
            Text(now, QuestBattleCodec.BuildText(sequence, 0, CitySuccessKnockoutsText, _battle), paced: true);
        }
        if (_city is { ByTimeLeft: false } && Knockouts >= CityTopKnockouts && !_cityTopSent)
        {
            _cityTopSent = true;
            Text(now, QuestBattleCodec.BuildText(sequence, 0, CityTopKnockoutsText, _battle), paced: true);
        }
        if (!_cityLayout!.TryUnit(_objectOf[target], out var row, out var kind, out var troopsBase))
            return;
        // An officer (quest 7): never back; his leader's fall is the chiefs' count or A Zhi's (QuestMissionRuntime.CityEvent.cs).
        if (kind == CityQuestCapf.Kind.Officer)
        {
            if (!_member[target])
                CityOfficerFell(target, sequence, packets);
            return;
        }
        // A garrison body of a base not yet taken counts to its fall by its type's rule (QuestMissionRuntime.CityBases.cs).
        if (kind == CityQuestCapf.Kind.Garrison && !_cityTaken[troopsBase])
            CityGarrisonFell(troopsBase, row, leader: !_member[target], sequence, packets);
        if (!_member[target] && (kind != CityQuestCapf.Kind.Garrison || CityGarrisonReturns(troopsBase)))
            _cityReturns.Add((now + SquadReturn, row));
    }

    /// <summary>The squads' returns (from <see cref="Poll"/> while the battle runs).</summary>
    private void CityPoll(int sequence, TimeSpan now, List<byte[]> packets)
    {
        CityEventTouches(sequence, now);
        var returned = CityArmGarrisons();
        for (var index = _cityReturns.Count - 1; index >= 0; index--)
        {
            if (_cityReturns[index].Due > now)
                continue;
            var row = _cityReturns[index].Row;
            _cityReturns.RemoveAt(index);
            // The group comes back whole: a member still standing leaves first (event 33, no K.O.).
            for (byte role = FirstEnemyRole; role <= LastEnemyRole; role++)
                if (_roleState[role] == RoleFielded && _objectOf[role] == row.Object)
                    Release(sequence, packets, role);
            _cityPending.Add(row);
            returned = true;
        }
        if (!returned && _cityPending.Count == 0)
            return;
        var fielded = CityFieldWaiting(sequence, packets);
        if (fielded)
            packets.Add(TutorialStageCodec.BuildSimulationActivation(sequence));
    }

    /// <summary>The next return of a squad, or null.</summary>
    private TimeSpan? CityNextDue
    {
        get
        {
            TimeSpan? next = null;
            foreach (var (due, _) in _cityReturns)
                if (next is null || due < next)
                    next = due;
            return next;
        }
    }

    /// <summary>The end at the time limit.</summary>
    private void CityReach(TimeSpan now, int sequence)
    {
        // A battle that ends on an event: its time limit is a failure (#20; QuestMissionRuntime.CityEvent.cs).
        if (_cityLayout!.Event is { } rules)
        {
            CityEventTimeUp(now, sequence, rules);
            return;
        }
        _cityReturns.Clear();
        _cityPending.Clear();
        var success = _city is { } city && Knockouts >= city.SuccessKnockouts;
        Text(now, QuestBattleCodec.BuildText(sequence, 0, success ? CitySuccessEnd : CityFailEnd, _battle), paced: true);
        _terminalDue = now + CityGradeAfterEnd;
        ConsoleLog.Info($"Battle quest {_battle.Task} (retail): the time is up at {now.TotalSeconds:0.0} s with {Knockouts} K.O.s: " +
            $"T35#{(success ? CitySuccessEnd : CityFailEnd)}, grade {CityEvaluation} in {CityGradeAfterEnd.TotalSeconds:0} s.");
    }

    /// <summary>Where the player comes back after a fall: the start (event 28, x / 10 and z / 10 within 0x4F).</summary>
    private byte[] CityRevive(int sequence) =>
        TutorialRetailFall.BuildRevive(sequence, (byte)(CityPlayer.X / 10), (byte)(CityPlayer.Z / 10), CityPlayer.Heading, TutorialRetailFall.ReviveMode);

    /// <summary>A city squad takes the field (event 15 for an object fielded before, event 29 with five roles).</summary>
    private void CityFieldOne(int sequence, List<byte[]> packets, CityQuestCapf.Row row)
    {
        if (_freeRoles.Count < CityQuestCapf.Members)
            ReleaseFallen(sequence, packets);
        if (_freeRoles.Count < CityQuestCapf.Members)
            throw new InvalidOperationException($"Quest {_battle.Task}: no five free roles for object {row.Object}.");
        if (!_fielded.Add(row.Object))
        {
            CityReserveBefore(sequence, packets, row);
            packets.Add(TutorialRetailWaves.BuildRearm(sequence, row.Object));
        }
        var leader = CityTake(row, member: false);
        var members = new byte[CityQuestCapf.Members - 1];
        var combined = (int)LeaderLife;
        for (var index = 0; index < members.Length; index++)
        {
            members[index] = CityTake(row, member: true);
            combined += HealthWire(members[index], MemberLife);
        }
        packets.Add(QuestBattleCodec.BuildGroupAt(sequence, row.Object, row.X, row.Z, row.Heading, members, leader, LeaderLife, checked((ushort)combined)));
    }

    private byte CityTake(CityQuestCapf.Row row, bool member)
    {
        var role = _freeRoles.Dequeue();
        if (_roleState[role] != RoleFree)
            throw new InvalidOperationException("A quest battle role was taken before its event 33.");
        _roleState[role] = RoleFielded;
        _member[role] = member;
        _objectOf[role] = row.Object;
        _prototypeOf[role] = row.Prototype;
        // The drops of the squads' leaders roll as 574's phase 2 (QuestMissionRuntime.Items.cs).
        _phaseOf[role] = QuestPhase.Troops;
        _life[role] = member ? MemberLife : LeaderLife;
        _placed[role] = false;
        _standing++;
        return role;
    }

    /// <summary>A city squad leader's drop at its reported place, else at its CAPF place (x × 50, z × 50).</summary>
    private void CityDrop(byte role, byte kind, int sequence, List<byte[]> packets)
    {
        int x, z;
        if (_placed[role])
            (x, z) = (_placeX[role], _placeZ[role]);
        else
        {
            if (!_cityLayout!.TryUnit(_objectOf[role], out var row, out _, out _))
                return;
            (x, z) = (row.X * QuestBattleCodec.WorldPerCapf, row.Z * QuestBattleCodec.WorldPerCapf);
            UnplacedDrops++;
        }
        _items.TrySpawn(kind, x, z, Elapsed, sequence, packets);
    }
}
