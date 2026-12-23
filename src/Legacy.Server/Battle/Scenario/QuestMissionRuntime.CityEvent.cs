using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle.Scenario;

internal sealed partial class QuestMissionRuntime
{
    private int _cityDraw;
    private ushort[] _cityPlaceNames = [];
    private readonly HashSet<ushort> _cityTouched = [];
    private readonly Dictionary<byte[], ushort> _citySpeakers = new(ReferenceEqualityComparer.Instance);
    private bool _cityLeaderHit;
    private int _cityChiefsFallen;

    /// <summary>The battle's draw k (1..5): A Zhi on place k; 0 before the start or for a battle without officers' names.</summary>
    internal int CityDraw => _cityDraw;

    /// <summary>The chiefs fallen (their leaders).</summary>
    internal int CityChiefsFallen => _cityChiefsFallen;

    /// <summary>Why the battle ended (for the logs and the record): the time, the chiefs or A Zhi.</summary>
    internal string CityEndReason { get; private set; } = "";

    /// <summary>The officer's task-local name by its object, for the battle's draw; false for any other object.</summary>
    internal bool TryCityName(ushort authored, out ushort name)
    {
        name = 0;
        if (_cityLayout?.Event is not { } rules || _cityPlaceNames.Length == 0)
            return false;
        var place = Array.IndexOf(rules.PlaceObjects, authored);
        if (place < 0)
            return false;
        name = _cityPlaceNames[place];
        return true;
    }

    /// <summary>
    /// The battle's draw k from the 02:06 (QuestBattle.CityDraw.cs): the same k names the officers in the world's pairs and here.
    /// </summary>
    internal void UseCityDraw(int k)
    {
        if (_cityLayout?.Event is not { } rules)
            return;
        if (_begun)
            throw new InvalidOperationException("The draw of a city quest battle is set before its 02:08.");
        CityNames(rules, k);
    }

    private void CityNames(CityEvent rules, int k)
    {
        _cityPlaceNames = rules.NamesOf(k);
        _cityDraw = k;
    }

    /// <summary>
    /// 02:08 of a battle with officers: the officers first (event 29 each), the squads nearest the player within the roles, the start's
    /// lines.
    /// </summary>
    private void CityEventReady(int sequence, List<byte[]> packets, CityEvent rules)
    {
        if (_cityDraw == 0)
            CityNames(rules, 1);
        foreach (var officer in _cityLayout!.Officers)
            CityFieldOne(sequence, packets, officer);
        _cityPending.AddRange(_cityLayout.Opening);
        CityFieldWaiting(sequence, packets);
        var leader = CityLeaderObject(rules);
        CitySpeech(TimeSpan.Zero, sequence, rules.StartBalloon, leader);
        Text(TimeSpan.Zero, QuestBattleCodec.BuildText(sequence, 0, rules.StartBanner, _battle), paced: true);
        Text(TimeSpan.Zero, QuestBattleCodec.BuildText(sequence, 65, rules.Objective, _battle), paced: false);
        ConsoleLog.Info($"Battle quest {_battle.Task} (retail): draw k = {_cityDraw}: A Zhi is object {leader}; names by place " +
            $"{string.Join(" ", rules.PlaceObjects.Select((authored, place) => $"{authored}=T{_battle.TextTable}#{_cityPlaceNames[place]}"))}; " +
            $"{_cityLayout.Officers.Length} officers and {_cityLayout.Opening.Length - _cityPending.Count} of {_cityLayout.Opening.Length} squads on the field.");
    }

    /// <summary>The object named A Zhi in this battle.</summary>
    private ushort CityLeaderObject(CityEvent rules) => rules.PlaceObjects[Array.IndexOf(_cityPlaceNames, rules.LeaderName)];

    /// <summary>A balloon of <paramref name="speaker"/> on the queue (dropped if the speaker's leader falls before it goes).</summary>
    private void CitySpeech(TimeSpan due, int sequence, ushort text, ushort speaker)
    {
        var packet = QuestBattleCodec.BuildSpeech(sequence, text, speaker, _battle);
        _citySpeakers[packet] = speaker;
        Text(due, packet, paced: true);
    }

    /// <summary>The role of <paramref name="authored"/>'s leader while it stands, else 0.</summary>
    private byte CityStandingLeader(ushort authored)
    {
        for (var role = FirstEnemyRole; role <= LastEnemyRole; role++)
            if (_roleState[role] == RoleFielded && !_member[role] && _objectOf[role] == authored)
                return role;
        return 0;
    }

    /// <summary>The player's first approach to each officer standing: his line once (from <see cref="CityPoll"/>).</summary>
    private void CityEventTouches(int sequence, TimeSpan now)
    {
        if (_cityLayout?.Event is not { } rules)
            return;
        var place = CityPlayerPlace;
        foreach (var officer in _cityLayout.Officers)
        {
            if (_cityTouched.Contains(officer.Object) || CityStandingLeader(officer.Object) is not (var role and > 0))
                continue;
            var (x, z) = _placed[role] ? (_placeX[role] / QuestBattleCodec.WorldPerCapf, _placeZ[role] / QuestBattleCodec.WorldPerCapf) : (officer.X, officer.Z);
            if (CitySquared(x, z, place) > CityQuestCapf.GarrisonNear * CityQuestCapf.GarrisonNear || !TryCityName(officer.Object, out var name) ||
                !rules.TouchLines.TryGetValue(name, out var line))
                continue;
            _cityTouched.Add(officer.Object);
            CitySpeech(now, sequence, line, officer.Object);
        }
    }

    /// <summary>The player's hit on a city NPC (taken): the first on A Zhi brings his line.</summary>
    private void CityEventHit(byte target, int sequence)
    {
        if (_cityLeaderHit || _cityLayout?.Event is not { } rules || _member[target] || _objectOf[target] != CityLeaderObject(rules))
            return;
        _cityLeaderHit = true;
        CitySpeech(Elapsed, sequence, rules.LeaderFirstHit, _objectOf[target]);
    }

    /// <summary>An officer's leader fell (its event 7 is in <paramref name="packets"/>): A Zhi ends the battle, a chief counts.</summary>
    private void CityOfficerFell(byte target, int sequence, List<byte[]> packets)
    {
        if (_cityLayout?.Event is not { } rules || !TryCityName(_objectOf[target], out var name))
            return;
        var speaker = _objectOf[target];
        // None of his lines after his fall.
        _texts.RemoveAll(entry => _citySpeakers.TryGetValue(entry.Packet, out var who) && who == speaker);
        var now = Elapsed;
        if (name == rules.LeaderName)
        {
            CityEventEnd(QuestEnding.EventFailure, sequence, now, [QuestBattleCodec.BuildText(sequence, 0, rules.LeaderFell, _battle)], "A Zhi fell");
            return;
        }
        _cityChiefsFallen++;
        if (_cityChiefsFallen >= rules.Chiefs)
        {
            var lines = rules.SuccessBalloons.Select(line => QuestBattleCodec.BuildSpeech(sequence, line, CityLeaderObject(rules), _battle))
                .Append(QuestBattleCodec.BuildText(sequence, 0, rules.SuccessBanner, _battle)).ToArray();
            CityEventEnd(QuestEnding.EventSuccess, sequence, now, lines, $"the {rules.Chiefs} chiefs fell");
            return;
        }
        // Not the last: his fall line in the frame of his event 7 (off the queue, the next text one TextTime later), then #3 on the queue.
        if (rules.FallLines.TryGetValue(name, out var fallLine))
        {
            packets.Add(QuestBattleCodec.BuildSpeech(sequence, fallLine, speaker, _battle));
            _textFree = (_textFree > now ? _textFree : now) + TextTime;
        }
        Text(now, QuestBattleCodec.BuildText(sequence, 0, rules.ChiefsRemain, _battle), paced: true);
        ConsoleLog.Info($"Battle quest {_battle.Task} (retail): chief {speaker} (T{_battle.TextTable}#{name}) fell at {now.TotalSeconds:0.0} s, " +
            $"{_cityChiefsFallen} of {rules.Chiefs}.");
    }

    /// <summary>
    /// The end on an event: the squads' returns and the waiting lines dropped, the closing lines on the queue, the Terminal (grade and
    /// 64:02) <see cref="CityGradeAfterEnd"/> after the last of them.
    /// </summary>
    private void CityEventEnd(QuestEnding ending, int sequence, TimeSpan now, byte[][] lines, string reason)
    {
        if (Ending != QuestEnding.None)
            return;
        Ending = ending;
        EndedAt = now;
        CityEndReason = reason;
        _cityReturns.Clear();
        _cityPending.Clear();
        _texts.Clear();
        _citySpeakers.Clear();
        foreach (var line in lines)
            Text(now, line, paced: true);
        var first = _textFree > now ? _textFree : now;
        _terminalDue = first + TextTime * Math.Max(0, lines.Length - 1) + CityGradeAfterEnd;
        ConsoleLog.Info($"Battle quest {_battle.Task} (retail): the end at {now.TotalSeconds:0.0} s ({reason}), {CitySecondsLeft} s left: " +
            $"{lines.Length} closing line(s), grade {CityEvaluation} at {_terminalDue.Value.TotalSeconds:0.0} s.");
    }

    /// <summary>The whole seconds left on the clock at the end: ⌊(limit ticks − elapsed ticks) / 60⌋, the ticks 60 a second.</summary>
    internal int CitySecondsLeft
    {
        get
        {
            var at = EndedAt ?? Elapsed;
            var ticks = (long)Math.Floor(at.TotalMilliseconds * 60 / 1000);
            return (int)Math.Max(0, (_battle.TimeLimitTicks - ticks) / 60);
        }
    }

    /// <summary>The time limit of a battle with events: #20, grade 0, the Terminal after it.</summary>
    private void CityEventTimeUp(TimeSpan now, int sequence, CityEvent rules)
    {
        _cityReturns.Clear();
        _cityPending.Clear();
        _texts.Clear();
        _citySpeakers.Clear();
        CityEndReason = "the time is up";
        Text(now, QuestBattleCodec.BuildText(sequence, 0, rules.TimeUp, _battle), paced: true);
        _terminalDue = (_textFree > now ? _textFree : now) + CityGradeAfterEnd;
        ConsoleLog.Info($"Battle quest {_battle.Task} (retail): the time is up at {now.TotalSeconds:0.0} s with {_cityChiefsFallen} chief(s) fallen: " +
            $"T{_battle.TextTable}#{rules.TimeUp}, grade 0.");
    }
}
