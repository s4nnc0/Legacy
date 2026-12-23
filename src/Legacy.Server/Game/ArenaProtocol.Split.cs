using Legacy.Server.Battle;
using Legacy.Server.Battle.Split;
using Legacy.Server.Diagnostics;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game;

/// <summary>The launch of a room under battleProcess: separate.</summary>
public static partial class ArenaProtocol
{
    /// <summary>A launch prepared up to its rules: what both places start the match from.</summary>
    private sealed record PreparedLaunch(ArenaRoomRegistry.Room Room, long Generation, IReadOnlyList<ArenaRoomRegistry.Member> Members,
        PvpKind Kind, List<CampaignMeleeObject> Objects, List<ArenaParticipant> Participants, List<string> LoadoutNotes,
        ArenaRules Rules, BattleHandoffRegistry Handoffs, BattlePresentation Presentation, long StartedTick);

    /// <summary>The end of the countdown on a launch thread; false (one line) when the launch threads hold too many already.</summary>
    private static bool ScheduleOnLaunchThreads(GameMatchLink split, ArenaRoomRegistry.Room room, long generation,
        IGameRepository repository)
    {
        var due = Environment.TickCount64 + FirstBattleWireCodec.LaunchDelaySeconds * 1000L;
        if (split.Scheduler.TrySchedule(due, () => LaunchOrReopen(room, generation, repository), launch: true))
            return true;
        ConsoleLog.Warning($"Game: Arena room 0x{room.Id:X8}: the launch threads hold {GameLaunchScheduler.LaunchCapacity} launches; " +
            "this launch runs on the thread pool.");
        return false;
    }

    /// <summary>
    /// The CreateMatch of a prepared launch, when the placement sends it to the Battle process; false when the match starts here now (the
    /// placement, or no live link took the request).
    /// </summary>
    private static bool TryLaunchRemote(GameMatchLink split, PreparedLaunch prepared)
    {
        var (room, generation, members, _, _, participants, _, rules, _, _, started) = prepared;
        if (split.Placement.Decide(participants, members.Count) is not null)
            return false;
        var matchId = Guid.NewGuid();
        var now = Environment.TickCount64;
        var expires = now + GameSplitSettings.HandoffSeconds * 1000L;
        var admissions = new BattleAdmission[participants.Count];
        var leases = new LinkLease[participants.Count];
        for (var index = 0; index < participants.Count; index++)
        {
            var participant = participants[index];
            var member = members.First(item => item.ConnectionId == participant.GameConnectionId);
            admissions[index] = new BattleAdmission(member.Account, member.Character, room.Id, member.ConnectionId, generation);
            leases[index] = LinkMatchMap.ToLink(admissions[index], member.Session.LoginToken, member.Session.RemoteAddress, expires);
        }
        var message = new CreateMatchMessage(matchId, split.Epoch, split.Client.Self.StorageIdentity, room.Id, generation,
            room.Settings.Tier, LinkMatchMap.ToLink(rules), participants.Select(LinkMatchMap.ToLink).ToArray(), leases,
            split.SupersededBy(admissions.Select(item => item.CharacterId)), now + split.Settings.CreateTimeoutMs);
        var launch = new RemoteLaunch
        {
            MatchId = matchId,
            RoomId = room.Id,
            Generation = generation,
            Admissions = admissions,
            StartedTick = started,
            Placed = created => PlacedRemote(prepared, split, matchId, created),
            Fallback = reason => FallbackLocal(prepared, matchId, reason),
            Forget = () => Launched.TryRemove((room.Id, generation), out _),
        };
        if (split.TrySend(message, launch, out var problem))
            return true;
        ConsoleLog.Warning($"Game: room 0x{room.Id:X8} launch {generation} starts in the town: " +
            (problem is null ? "no live link took its CreateMatch." : $"its CreateMatch is out of bounds ({problem})."));
        return false;
    }

    /// <summary>
    /// Created (on the link's reader): the launch entry, then 6C01 with the Battle process's port and 6D01 to every member, and the room's
    /// close two minutes later, as a launch here.
    /// </summary>
    private static void PlacedRemote(PreparedLaunch prepared, GameMatchLink split, Guid matchId, CreatedMessage created)
    {
        var (room, generation, members, kind, _, participants, notes, rules, _, presentation, started) = prepared;
        try
        {
            Launched[(room.Id, generation)] = members.Select(item => (item.ConnectionId, item.Account, item.Character)).ToArray();
            LogLoadouts(room, participants, notes);
            if (WeaponEmblems.On || ArenaMatch.WeaponElementOn) ConsoleLog.Info(WeaponBattleCopy.LaunchLine(room.Id, participants));
            var endpoint = new BattlePresentation(presentation.Address, checked((ushort)split.Settings.PublicPort));
            foreach (var member in members)
                ScenePresence.TryPush(member.ConnectionId,
                    [FirstBattleLobbyCodec.BuildEndpoint(endpoint), FirstBattleLobbyCodec.BuildStart()], null);
            ConsoleLog.Info($"Game: {kind.Name} room 0x{room.Id:X8} launched as match {matchId} in the Battle process (port " +
                $"{endpoint.Port}, Battle epoch {created.BattleEpoch:D}, generation {generation}, battle mode {rules.Mode}, map " +
                $"{rules.Map}, {rules.Bases.Count} bases, {rules.Sources.Count} NPC groups, {rules.TimeLimitSeconds / 60} min; " +
                $"decided {Environment.TickCount64 - started} ms after the countdown's end): " +
                string.Join(", ", participants.Select(item => $"p{item.Index} team {item.Team} {item.Name} object {item.Spawn.ObjectId}")) +
                "; 6C01/6D01 sent.");
        }
        catch
        {
            Launched.TryRemove((room.Id, generation), out _);
            ReopenAfterFault(room);
            throw;
        }
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromMinutes(2));
            ArenaRoomRegistry.Close(room);
            Launched.TryRemove((room.Id, generation), out _);
        });
    }

    /// <summary>A launch the Battle process did not take (refused, or no Created in time): the same match starts here.</summary>
    private static void FallbackLocal(PreparedLaunch prepared, Guid matchId, string reason)
    {
        try
        {
            if (Commit(prepared) is { } match)
                ConsoleLog.Info($"Game: match {matchId} started in the town as match {match.Id} ({reason}).");
        }
        catch (Exception exception)
        {
            ConsoleLog.Warning($"Game: Arena room 0x{prepared.Room.Id:X8} launch failed: {exception.Message}");
            ReopenAfterFault(prepared.Room);
        }
    }
}
