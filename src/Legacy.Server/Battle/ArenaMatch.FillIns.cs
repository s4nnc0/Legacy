using System.Text;
using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

/// <summary>The fill-in AI officers of a Melee Confront (<see cref="FillInOfficers"/>, testing.fillIns).</summary>
public sealed partial class ArenaMatch
{
    private static FillInTestingRule _fillInRule = FillInTestingRule.Off;

    /// <summary>The rule of every match created afterwards (set once at start).</summary>
    public static void UseFillInRule(FillInTestingRule rule) => _fillInRule = rule;

    public static FillInTestingRule FillInRule => _fillInRule;

    /// <summary>The rule this match was created under.</summary>
    private readonly FillInTestingRule _fillInMode = _fillInRule;

    private FillInState? _fillIns;
    private bool _fillInsChecked;

    private const int NoFillInDriver = -1;

    /// <summary>What is counted per place (<see cref="FillInState.Counts"/>).</summary>
    private enum FillInCount
    {
        Motion10, Motion11, Motion12, Path25, Facing15, Forwarded, Dropped, Stale, Released, Refused, Repeated,
        AiNpcOwner, AiNpcOthers, AiPlayerOwner, AiPlayerOthers, AiAi, PlayerAiOwner, PlayerAiOthers, NpcAiOwner, NpcAiOthers,
        Kinds,
    }

    /// <summary>The fill-in state of a match, in fixed arrays ([viewer × 8 + place] where two indexes meet).</summary>
    private sealed class FillInState
    {
        public FillInState(int[] seats, ushort life)
        {
            Seats = seats;
            Life = life;
            foreach (var place in seats)
                IsSeat[place] = true;
            Array.Fill(Driver, NoFillInDriver);
        }

        public readonly int[] Seats;
        public readonly ushort Life;
        public readonly bool[] IsSeat = new bool[ArenaBattleCodec.RoleCount];
        public readonly int[] Driver = new int[ArenaBattleCodec.RoleCount];
        public readonly bool[] Spawned = new bool[ArenaBattleCodec.RoleCount * ArenaBattleCodec.RoleCount];
        public readonly bool[] Told = new bool[ArenaBattleCodec.RoleCount * ArenaBattleCodec.RoleCount];
        public readonly bool[] Answered = new bool[ArenaBattleCodec.RoleCount * ArenaBattleCodec.RoleCount];
        public readonly DateTimeOffset[] RetryAt = new DateTimeOffset[ArenaBattleCodec.RoleCount * ArenaBattleCodec.RoleCount];
        public readonly int[] Retries = new int[ArenaBattleCodec.RoleCount * ArenaBattleCodec.RoleCount];
        public readonly bool[] Armed = new bool[ArenaBattleCodec.RoleCount];
        public readonly bool[] Eligible = new bool[ArenaBattleCodec.RoleCount];
        public readonly bool[] FirstPath = new bool[ArenaBattleCodec.RoleCount];
        public readonly bool[] DriverDown = new bool[ArenaBattleCodec.RoleCount];
        public readonly int[] DriverMotions = new int[ArenaBattleCodec.RoleCount];
        public readonly long[] Counts = new long[ArenaBattleCodec.RoleCount * (int)FillInCount.Kinds];
        public bool HandedOver;
        public bool Summarized;
        public DateTimeOffset NextLog;

        public ref long Count(int place, FillInCount kind) => ref Counts[place * (int)FillInCount.Kinds + (int)kind];
    }

    /// <summary>The fill-ins of the match, decided at its first population (null: the rule is off or there are none).</summary>
    private FillInState? FillIns()
    {
        if (_fillInMode == FillInTestingRule.Off || _fillInsChecked)
            return _fillIns;
        _fillInsChecked = true;
        if (FillInBattlesCover) return OtherBattleFillIns();
        if (EmptySinceLaunch is not null) return OneTeamFillIns();
        var seats = FillInOfficers.Seats(Participants, Rules, Objects, out var reason);
        if (seats.Length == 0 || Find(0) is not { } first)
        {
            AuthorityLine($"no fill-ins ({_fillInMode}): {(seats.Length == 0 ? reason : "no participant 0")}.");
            return null;
        }
        // Every world actor record carries the first participant's weapon (CampaignBattleCodec.BuildWorld), so the Life of a default
        // participant is that weapon's alone.
        var life = ArenaBattleProtocol.LifeOf(first.WeaponId);
        _fillIns = new FillInState(seats, life);
        ArmFillInCombat(_fillIns);
        AuthorityLine($"fill-ins ({_fillInMode}): {string.Join(", ", seats.Select(place => $"p{place} {FillInOfficers.DefaultName(place)} " +
            $"team {place % 2} object {Objects[place].ObjectId} Life {life}"))} (world weapon {first.WeaponId}); client default " +
            "records, no damage either way.");
        return _fillIns;
    }

    /// <summary>Event 32 of every fill-in in the population packet of a seat, before its event 31 of role 0.</summary>
    private void SpawnFillIns(ArenaBattleCodec.Events spawns, int viewer)
    {
        if (FillIns() is not { } state)
            return;
        ForgetFillInView(state, viewer);
        var line = new StringBuilder();
        foreach (var place in state.Seats)
        {
            var role = ArenaBattleCodec.RoleOf(viewer, place);
            if (role == 0)
                continue;
            if (FillInDownAtPopulation(place, line)) continue;
            ArenaBattleCodec.Spawn(spawns, place, Objects[place], state.Life, role);
            state.Spawned[viewer * ArenaBattleCodec.RoleCount + place] = true;
            line.Append(line.Length == 0 ? "" : ", ").Append($"p{place} role {role}");
        }
        AuthorityLine($"fill-in spawns to p{viewer}: {line} (event 32, before event 31 of role 0).");
    }

    /// <summary>
    /// Event 30 of every fill-in that has an owner, in the population answer of a seat that populates after the handover (after the packet
    /// with its event 32).
    /// </summary>
    private IReadOnlyList<byte[]> LateFillIns(int viewer, int sequence)
    {
        if (_fillIns is not { HandedOver: true } state)
            return [];
        var events = new ArenaBattleCodec.Events();
        var line = new StringBuilder();
        foreach (var place in state.Seats)
        {
            var index = viewer * ArenaBattleCodec.RoleCount + place;
            var driver = state.Driver[place];
            if (driver < 0 || driver == viewer || !state.Spawned[index])
                continue;
            var role = ArenaBattleCodec.RoleOf(viewer, place);
            ArenaBattleCodec.Handover(events, (byte)driver, role);
            state.Told[index] = true;
            line.Append(line.Length == 0 ? "" : ", ").Append($"p{place} role {role} (owner p{driver})");
        }
        if (events.Count == 0)
            return [];
        AuthorityLine($"fill-in owners to p{viewer} in its population answer: event 30 {line}.");
        return [events.Build(sequence)];
    }

    private bool RelayFillIn(int reporter, ReadOnlySpan<byte> payload, ArenaBattleCodec.ClientEvent item,
        Dictionary<int, ArenaBattleCodec.Events> relays, DateTimeOffset now)
    {
        if (_fillIns is not { } state)
            return false;
        // A report since the population: the client has its 02:07 answer (event 32 of every place).
        state.Armed[reporter] = true;
        if (item.Id is not (7 or 8 or 10 or 11 or 12 or 15 or 25 or 30) || item.BodyLength < 7)
            return false;
        var role = (byte)ArenaBattleCodec.ReadBits(payload, item.BodyOffset, 7);
        if (role is 0 or >= ArenaBattleCodec.RoleCount)
            return false;
        var place = ArenaBattleCodec.ParticipantOf(reporter, role);
        if (!state.IsSeat[place])
            return false;
        var index = reporter * ArenaBattleCodec.RoleCount + place;
        var driver = state.Driver[place];
        switch (item.Id)
        {
            case 7:
                state.Count(place, FillInCount.Released)++;
                state.RetryAt[index] = default;
                if (!state.Answered[index])
                {
                    state.Answered[index] = true;
                    AuthorityLine($"fill-in p{place}: p{reporter} answered event 30 (role {role}, owner p{driver}) with C2S 7.");
                }
                break;
            case 8:
                state.Count(place, FillInCount.Refused)++;
                state.Answered[index] = true;
                if (driver >= 0 && driver != reporter && state.Retries[index] < FillInOfficers.MaximumRetries)
                {
                    state.RetryAt[index] = now + FillInOfficers.RetryInterval;
                    AuthorityLine($"fill-in p{place}: p{reporter} answered event 30 (role {role}, owner p{driver}) with C2S 8, " +
                        $"again in {FillInOfficers.RetryInterval.TotalSeconds:0.0} s ({state.Retries[index] + 1}/{FillInOfficers.MaximumRetries}).");
                }
                break;
            case 30:
                state.Count(place, FillInCount.Stale)++;
                break;
            default:
                if (driver != reporter)
                {
                    state.Count(place, FillInCount.Dropped)++;
                    break;
                }
                state.Count(place, item.Id switch
                {
                    10 => FillInCount.Motion10,
                    11 => FillInCount.Motion11,
                    12 => FillInCount.Motion12,
                    25 => FillInCount.Path25,
                    _ => FillInCount.Facing15,
                })++;
                state.DriverMotions[reporter]++;
                if (PlayerMapShared) NoteMapFillIn(place, payload, item);
                var first = item.Id == 25 && !state.FirstPath[place];
                var relayed = first ? new StringBuilder() : null;
                for (var viewer = 0; viewer < ArenaBattleCodec.RoleCount; viewer++)
                {
                    var seen = viewer * ArenaBattleCodec.RoleCount + place;
                    if (viewer == reporter || !state.Spawned[seen] || !state.Told[seen] || !state.Armed[viewer] ||
                        _seats[viewer] is not { Populated: true, Connected: true })
                        continue;
                    var viewed = ArenaBattleCodec.RoleOf(viewer, place);
                    var relay = RelayTo(relays, viewer);
                    if (item.Id == 25)
                        ArenaBattleCodec.RelayPath(relay, viewed, payload, item.BodyOffset);
                    else if (item.Id == 15)
                        ArenaBattleCodec.RelayFacing(relay, viewed, payload, item.BodyOffset);
                    else
                        ArenaBattleCodec.Relay(relay, item.Id, viewed, payload, item.BodyOffset);
                    state.Count(place, FillInCount.Forwarded)++;
                    relayed?.Append(relayed.Length == 0 ? "" : ", ").Append($"p{viewer} as role {viewed}");
                }
                if (first)
                {
                    state.FirstPath[place] = true;
                    AuthorityLine($"fill-in p{place}: first C2S 25 from its owner p{reporter} (role {role}); relayed to " +
                        $"{(relayed!.Length == 0 ? "nobody yet" : relayed.ToString())}.");
                }
                break;
        }
        return true;
    }

    /// <summary>A hit report with a fill-in on either side (a player role 1..7 of the reporter that is an empty place).</summary>
    private bool NoteFillInHit(int reporter, WorldHit combat, bool attackerNpc, bool targetNpc)
    {
        if (_fillIns is not { } state)
            return false;
        if (!attackerNpc && combat.AttackerId >= ArenaBattleCodec.RoleCount ||
            !targetNpc && combat.TargetId >= ArenaBattleCodec.RoleCount)
            return false;
        var attacker = attackerNpc ? -1 : ArenaBattleCodec.ParticipantOf(reporter, combat.AttackerWire);
        var target = targetNpc ? -1 : ArenaBattleCodec.ParticipantOf(reporter, combat.TargetWire);
        var attackerFills = attacker >= 0 && state.IsSeat[attacker];
        var targetFills = target >= 0 && state.IsSeat[target];
        if (!attackerFills && !targetFills)
            return false;
        if (attackerFills && targetFills)
            state.Count(attacker, FillInCount.AiAi)++;
        else if (attackerFills)
        {
            var byOwner = state.Driver[attacker] == reporter;
            state.Count(attacker, targetNpc
                ? byOwner ? FillInCount.AiNpcOwner : FillInCount.AiNpcOthers
                : byOwner ? FillInCount.AiPlayerOwner : FillInCount.AiPlayerOthers)++;
        }
        else
        {
            var byOwner = state.Driver[target] == reporter;
            state.Count(target, attackerNpc
                ? byOwner ? FillInCount.NpcAiOwner : FillInCount.NpcAiOthers
                : byOwner ? FillInCount.PlayerAiOwner : FillInCount.PlayerAiOthers)++;
        }
        return true;
    }

    /// <summary>The clock of the fill-ins.</summary>
    private void FillInTick(DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        if (_fillIns is not { } state)
            return;
        if (Outcome is not null)
        {
            if (!state.Summarized)
            {
                state.Summarized = true;
                foreach (var place in state.Seats)
                    LogFillIn(state, place, "at the end");
            }
            return;
        }
        if (_startedAt is null)
            return;
        FillInCombatTick(state, now, outbound);
        if (_fillInMode == FillInTestingRule.Driven)
        {
            if (!state.HandedOver && FillInHandoverDue(now))
            {
                state.HandedOver = true;
                var line = new StringBuilder();
                foreach (var place in state.Seats)
                {
                    SetFillInDriver(state, place, ChooseFillInDriver(state, place, NoFillInDriver));
                    line.Append(line.Length == 0 ? "" : ", ").Append($"p{place} {(state.Driver[place] >= 0 ? $"p{state.Driver[place]}" : "none")}");
                }
                AuthorityLine($"fill-in handover ({FillInOfficers.HandoverDelay.TotalSeconds:0} s after the last population), " +
                    $"owners: {line}.");
            }
            if (state.HandedOver)
            {
                AdoptFillIns(state);
                RepeatRefusedFillIns(state, now, outbound);
                SendFillInOwners(state, outbound);
                WatchFillInDrivers(state);
            }
        }
        if (now < state.NextLog)
            return;
        if (state.NextLog != default)
            foreach (var place in state.Seats)
                LogFillIn(state, place, "so far");
        state.NextLog = now + TrafficLogInterval;
    }

    /// <summary>Every connected seat is in the battle, the last one <see cref="FillInOfficers.HandoverDelay"/> ago.</summary>
    private bool FillInHandoverDue(DateTimeOffset now)
    {
        var last = DateTimeOffset.MinValue;
        foreach (var seat in _seats)
        {
            if (seat is not { Connected: true })
                continue;
            if (!seat.Populated)
                return false;
            if (seat.PopulatedAt > last)
                last = seat.PopulatedAt;
        }
        return last != DateTimeOffset.MinValue && now - last >= FillInOfficers.HandoverDelay;
    }

    /// <summary>
    /// The player who may own a place now: of its team, in the battle and connected, reported since its population, with the place spawned.
    /// </summary>
    private int ChooseFillInDriver(FillInState state, int place, int except)
    {
        for (var participant = 0; participant < ArenaBattleCodec.RoleCount; participant++)
            state.Eligible[participant] = participant != except && !state.IsSeat[participant] && Find(participant) is not null &&
                _seats[participant] is { Populated: true, Connected: true } && state.Armed[participant] &&
                state.Spawned[participant * ArenaBattleCodec.RoleCount + place];
        if (OnePlayerDrives(place)) return EmptyTeamDriver(state, place);
        if (EmptyTeamDrives(place)) return EmptyTeamDriver(state, place);
        return FillInOfficers.DriverOf(place, state.Eligible, _down);
    }

    /// <summary>A new owner (or none) for a place: every client learns it again, with no refusal pending.</summary>
    private static void SetFillInDriver(FillInState state, int place, int driver)
    {
        state.Driver[place] = driver;
        for (var viewer = 0; viewer < ArenaBattleCodec.RoleCount; viewer++)
        {
            var index = viewer * ArenaBattleCodec.RoleCount + place;
            state.Told[index] = false;
            state.Answered[index] = false;
            state.RetryAt[index] = default;
            state.Retries[index] = 0;
        }
    }

    /// <summary>A place without an owner gets the first player of its team who may take it.</summary>
    private void AdoptFillIns(FillInState state)
    {
        foreach (var place in state.Seats)
        {
            if (state.Driver[place] >= 0)
                continue;
            var driver = ChooseFillInDriver(state, place, NoFillInDriver);
            if (driver < 0)
                continue;
            SetFillInDriver(state, place, driver);
            AuthorityLine($"fill-in p{place}: p{driver} owns it from now on (it had no owner).");
        }
    }

    /// <summary>A refused event 30 whose time has come, again (the owner unchanged).</summary>
    private void RepeatRefusedFillIns(FillInState state, DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        for (var viewer = 0; viewer < ArenaBattleCodec.RoleCount; viewer++)
            foreach (var place in state.Seats)
            {
                var index = viewer * ArenaBattleCodec.RoleCount + place;
                if (state.RetryAt[index] == default || now < state.RetryAt[index])
                    continue;
                state.RetryAt[index] = default;
                var driver = state.Driver[place];
                if (driver < 0 || driver == viewer || !state.Spawned[index] || !state.Armed[viewer] ||
                    _seats[viewer] is not { Populated: true, Connected: true })
                    continue;
                Queue(outbound, viewer, ArenaBattleCodec.Handover(new ArenaBattleCodec.Events(), (byte)driver,
                    ArenaBattleCodec.RoleOf(viewer, place)));
                state.Retries[index]++;
                state.Count(place, FillInCount.Repeated)++;
            }
    }

    /// <summary>
    /// Each client that does not know a place's owner yet, and may be told (in the battle, connected, reported since its population, the
    /// place spawned).
    /// </summary>
    private void SendFillInOwners(FillInState state, Dictionary<long, List<byte[]>> outbound)
    {
        for (var viewer = 0; viewer < ArenaBattleCodec.RoleCount; viewer++)
        {
            if (!state.Armed[viewer] || _seats[viewer] is not { Populated: true, Connected: true })
                continue;
            ArenaBattleCodec.Events? events = null;
            StringBuilder? handed = null;
            StringBuilder? owned = null;
            // Event 30 first, then 31 and the closing 43.
            for (var pass = 0; pass < 2; pass++)
                foreach (var place in state.Seats)
                {
                    var index = viewer * ArenaBattleCodec.RoleCount + place;
                    var driver = state.Driver[place];
                    if (driver < 0 || state.Told[index] || !state.Spawned[index] || (driver == viewer) != (pass == 1))
                        continue;
                    var role = ArenaBattleCodec.RoleOf(viewer, place);
                    events ??= new ArenaBattleCodec.Events();
                    if (pass == 1)
                    {
                        ArenaBattleCodec.Authorize(events, role);
                        if (owned is null) owned = new StringBuilder();
                        else owned.Append('/');
                        owned.Append(role);
                    }
                    else
                    {
                        ArenaBattleCodec.Handover(events, (byte)driver, role);
                        if (handed is null) handed = new StringBuilder();
                        else handed.Append(", ");
                        handed.Append($"role {role} (p{place}, owner p{driver})");
                    }
                    state.Told[index] = true;
                }
            if (events is null)
                continue;
            if (owned is not null)
                ArenaBattleCodec.Activate(events);
            Queue(outbound, viewer, events);
            AuthorityLine($"fill-in owners to p{viewer}: " +
                (owned is not null ? $"event 31 roles {owned} + 43" : "") + (owned is not null && handed is not null ? "; " : "") +
                (handed is not null ? $"event 30 {handed}" : "") + ".");
        }
    }

    /// <summary>A line when an owner withdraws or comes back (its places may stop while its own participant is down).</summary>
    private void WatchFillInDrivers(FillInState state)
    {
        for (var participant = 0; participant < ArenaBattleCodec.RoleCount; participant++)
        {
            if (state.DriverDown[participant] == _down[participant])
                continue;
            state.DriverDown[participant] = _down[participant];
            var drives = false;
            foreach (var place in state.Seats)
                drives |= state.Driver[place] == participant;
            if (!drives)
                continue;
            AuthorityLine($"fill-in: owner p{participant} {(_down[participant] ? "withdrew" : "is back")}; motions of its fill-ins " +
                $"since the last such line: {state.DriverMotions[participant]}.");
            state.DriverMotions[participant] = 0;
        }
    }

    private void LeaveFillIns(int leaving, Dictionary<long, List<byte[]>> outbound)
    {
        if (_fillIns is not { } state)
            return;
        ForgetFillInView(state, leaving);
        var moved = false;
        foreach (var place in state.Seats)
        {
            if (state.Driver[place] != leaving)
                continue;
            SetFillInDriver(state, place, NoFillInDriver);
            if (Outcome is not null)
                continue;
            var heir = ChooseFillInDriver(state, place, leaving);
            if (heir >= 0)
            {
                SetFillInDriver(state, place, heir);
                moved = true;
                AuthorityLine($"fill-in p{place}: its owner p{leaving} left; p{heir} owns it now.");
            }
            else
                AuthorityLine($"fill-in p{place}: its owner p{leaving} left; no player of team {place % 2} may take it, it stands.");
        }
        if (moved)
            SendFillInOwners(state, outbound);
    }

    /// <summary>A seat that connects again (02:06) starts with no fill-in: its client has none until its population.</summary>
    private void ForgetFillInSeat(int participant)
    {
        if (_fillIns is not { } state)
            return;
        ForgetFillInView(state, participant);
        foreach (var place in state.Seats)
            if (state.Driver[place] == participant)
                SetFillInDriver(state, place, NoFillInDriver);
    }

    private static void ForgetFillInView(FillInState state, int viewer)
    {
        var start = viewer * ArenaBattleCodec.RoleCount;
        Array.Clear(state.Spawned, start, ArenaBattleCodec.RoleCount);
        Array.Clear(state.Told, start, ArenaBattleCodec.RoleCount);
        Array.Clear(state.Answered, start, ArenaBattleCodec.RoleCount);
        Array.Clear(state.RetryAt, start, ArenaBattleCodec.RoleCount);
        Array.Clear(state.Retries, start, ArenaBattleCodec.RoleCount);
        state.Armed[viewer] = false;
    }

    private void LogFillIn(FillInState state, int place, string when)
    {
        long Of(FillInCount kind) => state.Count(place, kind);
        var driver = state.Driver[place];
        AuthorityLine($"fill-in p{place} {FillInOfficers.DefaultName(place)} ({(driver >= 0 ? $"owner p{driver}" : "no owner")}) {when}: " +
            $"C2S 10×{Of(FillInCount.Motion10)} 11×{Of(FillInCount.Motion11)} 12×{Of(FillInCount.Motion12)} " +
            $"25×{Of(FillInCount.Path25)} 15×{Of(FillInCount.Facing15)} from the owner ({Of(FillInCount.Forwarded)} relayed), " +
            $"{Of(FillInCount.Dropped)} from others dropped, C2S 30×{Of(FillInCount.Stale)}, answers C2S 7×{Of(FillInCount.Released)} " +
            $"8×{Of(FillInCount.Refused)}, event 30 again ×{Of(FillInCount.Repeated)}; hits AI→NPC {Of(FillInCount.AiNpcOwner)}/" +
            $"{Of(FillInCount.AiNpcOthers)}, AI→player {Of(FillInCount.AiPlayerOwner)}/{Of(FillInCount.AiPlayerOthers)}, " +
            $"player→AI {Of(FillInCount.PlayerAiOwner)}/{Of(FillInCount.PlayerAiOthers)}, NPC→AI {Of(FillInCount.NpcAiOwner)}/" +
            $"{Of(FillInCount.NpcAiOthers)} (reported by the owner/others), AI→AI {Of(FillInCount.AiAi)}.");
    }

    internal int FillInDriverOf(int place)
    {
        lock (_gate)
            return _fillIns is { } state && place is >= 0 and < ArenaBattleCodec.RoleCount && state.IsSeat[place] ? state.Driver[place] : -2;
    }

    internal bool FillInSpawnedFor(int viewer, int place)
    {
        lock (_gate)
            return _fillIns is { } state && viewer is >= 0 and < ArenaBattleCodec.RoleCount && place is >= 0 and < ArenaBattleCodec.RoleCount &&
                state.Spawned[viewer * ArenaBattleCodec.RoleCount + place];
    }

    internal (long FromOwner, long Forwarded, long Dropped, long Stale, long Released, long Refused, long Repeated, long Hits) FillInCountsOf(int place)
    {
        lock (_gate)
        {
            if (_fillIns is not { } state || place is < 0 or >= ArenaBattleCodec.RoleCount)
                return default;
            long Of(FillInCount kind) => state.Count(place, kind);
            var hits = 0L;
            for (var kind = FillInCount.AiNpcOwner; kind < FillInCount.Kinds; kind++)
                hits += Of(kind);
            return (Of(FillInCount.Motion10) + Of(FillInCount.Motion11) + Of(FillInCount.Motion12) + Of(FillInCount.Path25) +
                Of(FillInCount.Facing15), Of(FillInCount.Forwarded), Of(FillInCount.Dropped), Of(FillInCount.Stale),
                Of(FillInCount.Released), Of(FillInCount.Refused), Of(FillInCount.Repeated), hits);
        }
    }
}
