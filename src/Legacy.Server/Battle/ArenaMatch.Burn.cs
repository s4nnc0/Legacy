using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    /// <summary>The rule of every match started afterwards (testing.burn, set once at start).</summary>
    public static void UseBurnRule(BurnTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new ArgumentOutOfRangeException(nameof(rule), rule, "testing.burn must be off or ticks.");
        BurnRule = rule;
    }

    public static BurnTestingRule BurnRule { get; private set; } = BurnTestingRule.Off;

    private readonly BurnTestingRule _burn = BurnRule;

    /// <summary>This match's rule is not <see cref="BurnTestingRule.Off"/>.</summary>
    private bool BurnOn => _burn != BurnTestingRule.Off;

    /// <summary>The burn under element states: event 40 carries the burn bit (state 1) to the other clients too.</summary>
    private bool BurnShown => BurnOn && ElementStatesOn;

    /// <summary>The Life a burning actor loses each 0.25 s in fair weather.</summary>
    public const int BurnLife = 4;

    public static readonly TimeSpan BurnQuarter = TimeSpan.FromMilliseconds(250);

    /// <summary>A burn that nothing confirms for this long ends (a client whose C2S 16 is refused keeps the flag).</summary>
    public static readonly TimeSpan BurnWatchdog = TimeSpan.FromSeconds(20);

    /// <summary>A burning role's event 37 goes at most this often, and once more at the burn's end.</summary>
    public static readonly TimeSpan BurnShowInterval = TimeSpan.FromMilliseconds(500);

    /// <summary>The burn lines a match writes at most (queued, written after the match lock).</summary>
    public const int BurnTraceLines = 200;

    /// <summary>C2S 10: the burn flag after the 113 common bits.</summary>
    public const int ReportBurnBit = 113;
    public const int RunBurnBit = 63;

    /// <summary>C2S 10/11/12: the motion after role 7, x 16, height 12, z 16, heading 9 and flags 4.</summary>
    public const int ReportMotionBit = 64;

    /// <summary>C2S 16 and event 40 state bit 0: burning.</summary>
    public const byte BurningElementState = 1;

    /// <summary>The players' indexes and the world's NPC ids a burn is kept for (<see cref="NpcIds.Capacity"/>).</summary>
    private int BurnRoles => _burning.Length;

    private enum BurnEnd { Told, Motion, Fell, Left, Seat, Handover, Gone, Reassigned, Watchdog }

    private static readonly string[] BurnEndNames = ["told", "motion", "fell", "left", "new seat", "handover", "gone", "reassigned", "watchdog"];

    private readonly bool[] _burning = new bool[NpcIds.Capacity];
    private readonly DateTimeOffset[] _burnFrom = new DateTimeOffset[NpcIds.Capacity];
    private readonly DateTimeOffset[] _burnSeen = new DateTimeOffset[NpcIds.Capacity];
    private readonly DateTimeOffset[] _burnLast = new DateTimeOffset[NpcIds.Capacity];
    private readonly DateTimeOffset[] _burnShownAt = new DateTimeOffset[NpcIds.Capacity];
    private readonly int[] _burnOwner = new int[NpcIds.Capacity];
    private readonly Seat?[] _burnSeat = new Seat?[NpcIds.Capacity];
    private readonly int[] _burnFall = new int[NpcIds.Capacity];
    private readonly int[] _burnTaken = new int[NpcIds.Capacity];
    private readonly bool[] _burnUnshown = new bool[NpcIds.Capacity];
    private readonly bool[] _burnChanged = new bool[ArenaBattleCodec.RoleCount];

    /// <summary>An NPC role's last C2S 16 state from its owner, and that owner.</summary>
    private readonly byte[] _npcElementState = new byte[NpcIds.Capacity];
    private readonly int[] _npcElementStateOwner = Enumerable.Repeat(NoOwner, NpcIds.Capacity).ToArray();

    /// <summary>[viewer × 128 + role]: event 40 set the burn on the viewer's copy of an NPC role, and the seat it went to.</summary>
    private readonly bool[] _fireShown = new bool[ArenaBattleCodec.RoleCount * NpcIds.Capacity];
    private readonly Seat?[] _fireShownSeat = new Seat?[ArenaBattleCodec.RoleCount * NpcIds.Capacity];

    private readonly int[] _burnEnds = new int[BurnEndNames.Length];
    private int _burnCount;
    private int _burnLines;
    private int _burnNpcStarts;
    private int _burnPlayerStarts;
    private int _burnAgain;
    private int _burnNpcLife;
    private int _burnPlayerLife;
    private int _burnLifeEvents;
    private int _burnLifeHeld;
    private int _burnFrozen;
    private int _burnGuarded;
    private int _fireSet;
    private int _fireCleared;
    private int _fireHeld;

    /// <summary>The start line of testing.burn.</summary>
    public static string BurnStartLine(BurnTestingRule rule, ElementStatesTestingRule states, int reactionSets) =>
        $"Burn: {rule} (" + (rule == BurnTestingRule.Ticks
            ? $"a burning actor loses {BurnLife} Life every 0.25 s, never below 1, with no Musou and no K.O.: an NPC from a fire hit its " +
              "owner's client reports with bit 0 (the move's own fire, a True Musou row, a fire orb) or from its owner's C2S 16, a player " +
              "from its own C2S 10 or 16; the burn ends with the owner's C2S 16 (a player's C2S 10 or 26 too) without it, a motion outside " +
              $"the hit reactions, a fall, a leave, a handover, a new group in the role or {BurnWatchdog.TotalSeconds:0} s without a sign; " +
              $"event 37 at most every {BurnShowInterval.TotalSeconds:0.0} s a role; " + (reactionSets > 0
                ? $"the hit reactions (motion flag 0x800) of {reactionSets} action sets from the client's ACTT"
                : "no hit reaction table: a motion ends no burn") + (states == ElementStatesTestingRule.Off
                ? "; elementStates off: the flame stays on the owner's screen alone"
                : "; with elementStates on, event 40 carries the burn bit too: a player's to the seats that hold it, an NPC's to every " +
                  "seat but its owner's, its end to them and at a handover to the old owner")
            : "a burning actor loses no Life; the flame is its owner's alone") + ").";

    /// <summary>The viewer's client read its population answer (its first report since), the gate of event 37 and 40 here.</summary>
    private bool BurnReady(int viewer, out Seat seat)
    {
        seat = null!;
        if (viewer is < 0 or >= ArenaBattleCodec.RoleCount || _seats[viewer] is not { Populated: true, Connected: true } held ||
            !ReferenceEquals(_elementStateReady[viewer], held))
            return false;
        seat = held;
        return true;
    }

    /// <summary>The viewer holds the player's role: it is ready and, for another player, got that player's event 32.</summary>
    private bool BurnHolds(int viewer, int owner) =>
        BurnReady(viewer, out _) && (viewer == owner || _spawnSeen[viewer * ArenaBattleCodec.RoleCount + owner]);

    private bool BurnLine() => _burnLines < BurnTraceLines && _burnLines++ < BurnTraceLines;

    private static string BurnName(int index) => index < ArenaBattleCodec.RoleCount ? $"p{index}" : $"NPC role {index}";

    /// <summary>
    /// The motion is a hit reaction of the player's action set (any set when the set is unknown; not judged without the table).
    /// </summary>
    private bool PlayerReaction(int participant, int motion) =>
        SpiritMovesOn && SpiritSetOf(participant) is >= 0 and var spiritSet ? !BattleHitStun.Loaded || BattleHitStun.InHitReaction(spiritSet, motion) :
        !BattleHitStun.Loaded || BattleHitStun.InHitReaction(_seats[participant]?.Musou?.ActionSet ?? -1, motion);

    private static bool NpcReaction(int motion) => !BattleHitStun.Loaded || BattleHitStun.InHitReactionAnySet(motion);

    private void StartBurn(int index, DateTimeOffset now)
    {
        _burning[index] = true;
        _burnCount++;
        (_burnFrom[index], _burnSeen[index], _burnLast[index], _burnShownAt[index]) = (now, now, now, default);
        (_burnTaken[index], _burnUnshown[index]) = (0, false);
    }

    /// <summary>
    /// The report's own signs, in order, before its hits (a hit of this report lights an NPC afterwards, so a motion reported with it never
    /// ends that burn).
    /// </summary>
    private void ObserveBurn(int participant, ReadOnlySpan<byte> payload, IReadOnlyList<ArenaBattleCodec.ClientEvent> events,
        DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        if (participant is < 0 or >= ArenaBattleCodec.RoleCount)
            return;
        CheckBurnOwners(now, outbound);
        for (var index = 0; index < events.Count; index++)
        {
            var item = events[index];
            switch (item.Id)
            {
                case 10 or 11 or 12 when item.BodyLength >= ReportMotionBit + 8:
                {
                    var role = RoleIn(participant, ArenaBattleCodec.ReadBits(payload, item.BodyOffset, 7));
                    var motion = (int)ArenaBattleCodec.ReadBits(payload, item.BodyOffset + ReportMotionBit, 8);
                    if (role == 0 && item.Id == 10 && item.BodyLength > ReportBurnBit)
                    {
                        // A flag with a motion outside the hit reactions is a C2S 16 the client could not send.
                        var flag = ArenaBattleCodec.ReadBits(payload, item.BodyOffset + ReportBurnBit, 1) != 0;
                        var burning = flag && PlayerReaction(participant, motion);
                        PlayerTells(participant, burning, flag && !burning ? $"C2S 10, motion {motion} outside the hit reactions" : "C2S 10",
                            now, outbound);
                    }
                    else if (role == 0)
                        BurnMotion(participant, PlayerReaction(participant, motion), motion, now, outbound);
                    else if (ArenaNpcField.IsNpcRole(role) && _burning[role] && DeciderOf(role, participant) == participant)
                        BurnMotion(role, NpcReaction(motion), motion, now, outbound);
                    break;
                }
                case 26 when item.BodyLength > RunBurnBit:
                    // Bit 63 set says nothing: C2S 26 also goes with no motion test; clear, the client has put it out.
                    if (ArenaBattleCodec.ReadBits(payload, item.BodyOffset + RunBurnBit, 1) == 0)
                        PlayerTells(participant, false, "C2S 26", now, outbound);
                    break;
                case ElementStateEvent when item.BodyLength == ElementStateBits:
                {
                    var role = RoleIn(participant, ArenaBattleCodec.ReadBits(payload, item.BodyOffset, 7));
                    var state = (byte)ArenaBattleCodec.ReadBits(payload, item.BodyOffset + 7, 3);
                    var burning = (state & BurningElementState) != 0;
                    if (role == 0)
                        PlayerTells(participant, burning, "C2S 16", now, outbound);
                    else if (ArenaNpcField.IsNpcRole(role) && DeciderOf(role, participant) == participant)
                    {
                        (_npcElementState[role], _npcElementStateOwner[role]) = (state, participant);
                        if (burning)
                            IgniteNpc(role, participant, "C2S 16 of its owner", now, outbound);
                        else if (_burning[role])
                            EndBurn(role, BurnEnd.Told, "C2S 16 of its owner", now, outbound);
                    }
                    break;
                }
            }
        }
    }

    /// <summary>A motion of a burning actor: a hit reaction confirms the burn, any other motion ends it.</summary>
    private void BurnMotion(int index, bool reaction, int motion, DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        if (!_burning[index])
            return;
        if (reaction)
            _burnSeen[index] = now;
        else
            EndBurn(index, BurnEnd.Motion, $"motion {motion}, no hit reaction", now, outbound);
    }

    /// <summary>The player's own client tells whether its actor burns.</summary>
    private void PlayerTells(int participant, bool burning, string how, DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        if (_burning[participant])
            PlayerStillBurns(participant, now, outbound);
        if (!burning)
        {
            if (_burning[participant])
                EndBurn(participant, BurnEnd.Told, how, now, outbound);
            return;
        }
        if (_burning[participant])
        {
            _burnSeen[participant] = now;
            return;
        }
        if (_down[participant] || _gone[participant] || _seats[participant] is not { Populated: true, Connected: true } seat)
            return;
        StartBurn(participant, now);
        (_burnSeat[participant], _burnFall[participant], _burnChanged[participant]) = (seat, _withdrawals[participant], true);
        _burnPlayerStarts++;
        if (WeatherBurnSlow && BurnLine())
            AuthorityLine($"burn on p{participant} (its own client, {how}): {WeatherBurnLife} Life every 0.25 s while it burns ({BattleWeather.Name(_weather)}), never below 1."); else
        if (BurnLine())
            AuthorityLine($"burn on p{participant} (its own client, {how}): {BurnLife} Life every 0.25 s while it burns, never below 1.");
    }

    /// <summary>
    /// An accepted hit on an NPC role, before its event 37 (and 7): a fall ends the burn (the others' copies lose the flame while the role
    /// is still bound).
    /// </summary>
    private void BurnFromHit(int reporter, int attacker, ushort role, bool fell, DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        if (fell)
        {
            if (_burning[role])
                EndBurn(role, BurnEnd.Fell, "fell to a hit", now, outbound, life: false);
            return;
        }
        if (_reportedHit is not { } hit || (hit.Flags & ElementHitFlag) == 0 || CounterWithoutElement(attacker, hit.Flags))
            return;
        var line = _burnLines < BurnTraceLines;
        var (element, _, source) = ElementOf(attacker, hit, describe: line);
        if (element != BattleMoveElements.Fire)
            return;
        var how = line ? $"p{attacker} {Move()} flags 0x{hit.Flags:X2}, fire: {source}" : "";
        string? refusal = null;
        if (_npcOwner[role] != reporter)
            refusal = $"p{reporter} does not own it now";
        else if (_npcElementStateOwner[role] == reporter && (_npcElementState[role] & FrozenElementState) != 0)
        {
            _burnFrozen++;
            refusal = $"frozen (C2S 16 state {_npcElementState[role]})";
        }
        else if (_motionKnown[role] && BattleHitStun.GuardsInAnySet(_lastMotion[role]))
        {
            _burnGuarded++;
            refusal = $"guarding (motion {_lastMotion[role]})";
        }
        if (refusal is null)
        {
            IgniteNpc(role, reporter, how, now, outbound);
            return;
        }
        if (BurnLine())
            AuthorityLine($"no burn on NPC role {role} ({how}): {refusal}.");
    }

    private void IgniteNpc(ushort role, int owner, string how, DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        if (_burning[role])
            NpcStillBurns(role, now, outbound);
        if (_burning[role])
        {
            _burnSeen[role] = now;
            _burnAgain++;
            return;
        }
        if (_npcs.TeamOf(role) < 0 || _npcs.HealthOf(role) == 0 || _npcOwner[role] != owner)
            return;
        StartBurn(role, now);
        NotePathsBurn(role);
        _burnOwner[role] = owner;
        _burnNpcStarts++;
        if (WeatherBurnSlow && BurnLineOf(role))
            AuthorityLine($"burn on NPC role {role} (p{owner}'s; {how}): {WeatherBurnLife} Life every 0.25 s while it burns ({BattleWeather.Name(_weather)}), never below 1."); else
        if (BurnLineOf(role))
            AuthorityLine($"burn on NPC role {role} (p{owner}'s; {how}): {BurnLife} Life every 0.25 s while it burns, never below 1.");
        if (!BurnShown)
            return;
        ShowNpcFire(role, owner);
        FlushFireSends(outbound);
    }

    private readonly List<(int Viewer, ushort Role, byte State)> _fireSends = [];

    /// <summary>Event 40 state 1 of an NPC role to every ready seat but its owner's (an NPC's state is the same role everywhere).</summary>
    private void ShowNpcFire(ushort role, int owner)
    {
        List<string>? held = null;
        for (var viewer = 0; viewer < ArenaBattleCodec.RoleCount; viewer++)
        {
            if (viewer == owner || _seats[viewer] is not { Populated: true, Connected: true })
                continue;
            if (!BurnReady(viewer, out var seat))
            {
                _fireHeld++;
                (held ??= []).Add($"p{viewer}");
                continue;
            }
            var slot = viewer * BurnRoles + role;
            (_fireShown[slot], _fireShownSeat[slot]) = (true, seat);
            _fireSends.Add((viewer, role, BurningElementState));
            _fireSet++;
        }
        if (held is not null && BurnLineOf(role))
            AuthorityLine($"NPC role {role} burns: event 40 held from [{string.Join(", ", held)}] (no report since its population).");
    }

    /// <summary>
    /// Event 40 state 0 of an NPC role to every seat whose copy event 40 set burning, and at a handover to the old owner, whose own copy
    /// burned and is another client's now.
    /// </summary>
    private void HideNpcFire(ushort role, int oldOwner, bool send)
    {
        for (var viewer = 0; viewer < ArenaBattleCodec.RoleCount; viewer++)
        {
            var slot = viewer * BurnRoles + role;
            var shown = _fireShown[slot] && _seats[viewer] is { } seat && ReferenceEquals(_fireShownSeat[slot], seat);
            (_fireShown[slot], _fireShownSeat[slot]) = (false, null);
            var old = viewer == oldOwner && _seats[viewer] is { Populated: true, Connected: true };
            if (!send || !shown && !old || _seats[viewer] is not { Connected: true })
                continue;
            _fireSends.Add((viewer, role, 0));
            _fireCleared++;
        }
    }

    /// <summary>The queued event 40 of NPC roles, one packet a seat.</summary>
    private void FlushFireSends(Dictionary<long, List<byte[]>> outbound)
    {
        if (_fireSends.Count == 0)
            return;
        for (var viewer = 0; viewer < ArenaBattleCodec.RoleCount; viewer++)
        {
            ArenaBattleCodec.Events? events = null;
            foreach (var (to, role, state) in _fireSends)
                if (to == viewer && SeatShows(viewer, role, out var local))
                    ArenaBattleCodec.ElementState(events ??= new ArenaBattleCodec.Events(), local, state);
            if (events is not null)
                Queue(outbound, viewer, events);
        }
        _fireSends.Clear();
    }

    /// <summary>The player's burn is still its own client's: same seat, no fall since, not down, not gone.</summary>
    private bool PlayerStillBurns(int participant, DateTimeOffset now, Dictionary<long, List<byte[]>>? outbound)
    {
        if (_gone[participant] || _seats[participant] is not { Connected: true })
            EndBurn(participant, BurnEnd.Left, "left", now, outbound, life: false);
        else if (_down[participant] || _withdrawals[participant] != _burnFall[participant])
            EndBurn(participant, BurnEnd.Fell, "fell", now, outbound, life: false);
        else if (!ReferenceEquals(_seats[participant], _burnSeat[participant]))
            EndBurn(participant, BurnEnd.Seat, "a new seat", now, outbound, life: false);
        else
            return true;
        return false;
    }

    /// <summary>The NPC role still holds the burning member and its owner: else the burn ends.</summary>
    private bool NpcStillBurns(ushort role, DateTimeOffset now, Dictionary<long, List<byte[]>>? outbound)
    {
        if (_npcs.TeamOf(role) < 0 || _npcs.HealthOf(role) == 0)
            EndBurn(role, BurnEnd.Gone, "no longer in the field", now, outbound, life: false, fire: false);
        else if (_npcOwner[role] != _burnOwner[role])
            EndBurn(role, BurnEnd.Handover, _npcOwner[role] >= 0 ? $"handover p{_burnOwner[role]} -> p{_npcOwner[role]}" :
                $"p{_burnOwner[role]} let it go", now, outbound, oldOwner: _burnOwner[role]);
        else
            return true;
        return false;
    }

    /// <summary>Every burning NPC role whose owner changed (a handover answered with C2S 7, a leave, a forgotten owner).</summary>
    private void CheckBurnOwners(DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        if (_burnCount == 0)
            return;
        for (var role = (int)CampaignNpcPlanner.FirstNpcRole; role < BurnRoles; role++)
            if (_burning[role])
                NpcStillBurns((ushort)role, now, outbound);
        FlushFireSends(outbound);
    }

    /// <summary>A new group takes the role (AssignOwners): its actor is new, nothing of the old burn or state is its.</summary>
    private void ForgetBurn(ushort role, DateTimeOffset now)
    {
        if (role >= BurnRoles)
            return;
        if (_burning[role])
            EndBurn(role, BurnEnd.Reassigned, "a new group in the role", now, null, life: false, fire: false);
        (_npcElementState[role], _npcElementStateOwner[role]) = (0, NoOwner);
        for (var viewer = 0; viewer < ArenaBattleCodec.RoleCount; viewer++)
            (_fireShown[viewer * BurnRoles + role], _fireShownSeat[viewer * BurnRoles + role]) = (false, null);
    }

    private void EndBurn(int index, BurnEnd end, string how, DateTimeOffset now, Dictionary<long, List<byte[]>>? outbound,
        int oldOwner = NoOwner, bool life = true, bool fire = true)
    {
        if (!_burning[index])
            return;
        _burning[index] = false;
        _burnCount--;
        _burnEnds[(int)end]++;
        if (_burnUnshown[index] && life && outbound is not null)
            SendBurnLives([index], now, outbound);
        _burnUnshown[index] = false;
        if (index < ArenaBattleCodec.RoleCount)
            _burnChanged[index] = true;
        else if (BurnShown)
        {
            HideNpcFire((ushort)index, oldOwner, fire && outbound is not null);
            if (outbound is not null)
                FlushFireSends(outbound);
        }
        if (BurnLineOf(index))
            AuthorityLine($"burn off {BurnName(index)} ({how}) after {(now - _burnFrom[index]).TotalSeconds:0.00} s, {_burnTaken[index]} Life.");
    }

    private void BurnTick(DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        if (_burnCount == 0)
            return;
        List<int>? show = null;
        for (var index = 0; index < BurnRoles; index++)
        {
            if (!_burning[index])
                continue;
            if (index < ArenaBattleCodec.RoleCount ? !PlayerStillBurns(index, now, outbound) : !NpcStillBurns((ushort)index, now, outbound))
                continue;
            if (now - _burnSeen[index] >= BurnWatchdog)
            {
                EndBurn(index, BurnEnd.Watchdog, $"watchdog: {BurnWatchdog.TotalSeconds:0} s without a sign", now, outbound);
                continue;
            }
            var quarters = (now - _burnLast[index]).Ticks / BurnQuarter.Ticks;
            if (quarters > 0)
            {
                _burnLast[index] += TimeSpan.FromTicks(BurnQuarter.Ticks * quarters);
                var taken = index < ArenaBattleCodec.RoleCount ? BurnPlayer(index, quarters, now) : BurnNpc((ushort)index, quarters);
                if (taken > 0)
                {
                    _burnTaken[index] += taken;
                    _burnUnshown[index] = true;
                    if (index < ArenaBattleCodec.RoleCount) _burnPlayerLife += taken; else _burnNpcLife += taken;
                }
            }
            if (_burnUnshown[index] && now - _burnShownAt[index] >= BurnShowInterval)
                (show ??= []).Add(index);
        }
        FlushFireSends(outbound);
        if (show is not null)
            SendBurnLives(show, now, outbound);
    }

    /// <summary>A player's Life in the client's own units (Life 107/175): 4 a quarter, never below 1.</summary>
    private int BurnPlayer(int participant, long quarters, DateTimeOffset now)
    {
        if (now < _protectedUntil[participant] || _health[participant] <= 1)
            return 0;
        if (WeatherDamageOn) return BurnPlayerBy(participant, quarters, WeatherBurnLife);
        var life = (int)Math.Max(1, _health[participant] - BurnLife * quarters);
        var taken = _health[participant] - life;
        _health[participant] = (ushort)life;
        return taken;
    }

    /// <summary>
    /// An NPC loses what makes the Life it is shown (event 37, <see cref="ShownLife"/>) 4 a quarter lower, never below 1: the least server
    /// Life whose shown Life is that; returns the shown Life it lost.
    /// </summary>
    private int BurnNpc(ushort role, long quarters)
    {
        var health = _npcs.HealthOf(role);
        if (health <= 1)
            return 0;
        if (WeatherDamageOn) return BurnNpcBy(role, health, quarters, WeatherBurnLife);
        var shown = ShownLife(role, health);
        var target = (int)Math.Max(1, shown - BurnLife * quarters);
        int low = 1, high = health;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (ShownLife(role, (ushort)middle) >= target)
                high = middle;
            else
                low = middle + 1;
        }
        if (!_npcs.TryBurn(role, (ushort)low))
            return 0;
        return shown - ShownLife(role, (ushort)low);
    }

    /// <summary>
    /// Event 37 of the burning actors to every ready seat (a player's only to seats that hold it), one packet a seat for the NPC roles.
    /// </summary>
    private void SendBurnLives(List<int> indexes, DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        for (var viewer = 0; viewer < ArenaBattleCodec.RoleCount; viewer++)
        {
            if (_seats[viewer] is not { Populated: true, Connected: true })
                continue;
            var ready = BurnReady(viewer, out _);
            ArenaBattleCodec.Events? npcs = null;
            foreach (var index in indexes)
            {
                if (index < ArenaBattleCodec.RoleCount ? !BurnHolds(viewer, index) : !ready)
                {
                    _burnLifeHeld++;
                    continue;
                }
                _burnLifeEvents++;
                if (index < ArenaBattleCodec.RoleCount)
                {
                    Queue(outbound, viewer, ArenaBattleCodec.Health(new ArenaBattleCodec.Events(), ArenaBattleCodec.RoleOf(viewer, index), _health[index]));
                    continue;
                }
                var role = (ushort)index;
                if (!SeatShows(viewer, role, out var local))
                    continue;
                ArenaBattleCodec.Health(npcs ??= new ArenaBattleCodec.Events(), local, ShownLife(role, _npcs.HealthOf(role)));
                if (npcs.Count < LifeEventsPerPacket)
                    continue;
                Queue(outbound, viewer, npcs);
                npcs = null;
            }
            if (npcs is not null)
                Queue(outbound, viewer, npcs);
        }
        foreach (var index in indexes)
            (_burnShownAt[index], _burnUnshown[index]) = (now, false);
    }

    /// <summary>One line at the end of a match that saw a burn or a refused one (queued; written after the match lock).</summary>
    private void LogBurnSummary()
    {
        if (_burnNpcStarts + _burnPlayerStarts + _burnFrozen + _burnGuarded == 0)
            return;
        AuthorityLine($"burn ({_burn}): {_burnNpcStarts} on NPC roles, {_burnPlayerStarts} on players, {_burnAgain} lit again while burning, " +
            $"{_burnFrozen} frozen and {_burnGuarded} guarding not lit; Life taken {_burnNpcLife} from NPCs (as shown), {_burnPlayerLife} " +
            $"from players; event 37 {_burnLifeEvents} sent, {_burnLifeHeld} held; ends [" +
            string.Join(", ", BurnEndNames.Select((name, index) => $"{name} {_burnEnds[index]}")) + "]" +
            (BurnShown ? $"; event 40 burn {_fireSet} set and {_fireCleared} cleared on NPC copies, {_fireHeld} held" : "") + ".");
    }
}
