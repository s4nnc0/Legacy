using Legacy.Server.Diagnostics;
using Legacy.Server.Game;

namespace Legacy.Server.Battle;

/// <summary>The battle clock, the place a withdrawn player comes back at, and the other players' K.O. milestone lines.</summary>
public sealed partial class ArenaMatch
{
    public const int ClockTicksPerSecond = 60;

    /// <summary>How often the clocks are set again.</summary>
    public static readonly TimeSpan ClockSyncInterval = TimeSpan.FromSeconds(10);

    /// <summary>The K.O. counts of table 33 #3..#6 (0x20FFC1..0x20FFC4).</summary>
    public static readonly IReadOnlyList<int> KnockoutMilestones = [300, 500, 1000, 2000];

    public const ushort FirstMilestoneMessage = 3;

    /// <summary>Whether the K.O. milestone lines are sent (event 22 command 73, the chat log).</summary>
    public static bool AnnounceMilestones { get; set; } = true;

    private DateTimeOffset _nextClockSync;
    private readonly int[] _milestonesSent = new int[ArenaBattleCodec.RoleCount];
    private readonly int[] _lastRevivalBase = Enumerable.Repeat(-1, ArenaBattleCodec.RoleCount).ToArray();

    /// <summary>The server's clock in 60-Hz ticks since the battle began (the first population).</summary>
    private uint ClockTicks(DateTimeOffset now) => _startedAt is { } started
        ? (uint)Math.Clamp((now - started).TotalMilliseconds * ClockTicksPerSecond / 1000, 0, ArenaBattleCodec.ClockMaximumTicks)
        : 0;

    private void SyncClocks(DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        if (now < _nextClockSync) return;
        _nextClockSync = now + ClockSyncInterval;
        var ticks = ClockTicks(now);
        foreach (var seat in PopulatedSeats(-1))
            Queue(outbound, seat.Participant,
                ArenaBattleCodec.Acknowledge(ArenaBattleCodec.SetClock(new ArenaBattleCodec.Events(), ticks)));
    }

    /// <summary>The place a withdrawn player comes back at, with the log's name for it.</summary>
    private (CampaignMeleeObject Place, string Name) RevivalPlace(ArenaParticipant participant)
    {
        var team = participant.Team;
        var (x, z) = _positions[participant.Index];
        var cellX = x / 50;
        var cellZ = z / 50;
        CampaignMeleeBase? best = null;
        var bestDistance = 32;
        foreach (var definition in Rules.Bases)
        {
            if (_npcs.OwnerOf(definition.Index) != team + 1 || definition.IsFake ||
                definition.IsSupply && _npcs.HasFallen(definition.Index)) continue;
            if (definition.CellX == cellX && definition.CellZ == cellZ) continue;
            if (definition.Index == _lastRevivalBase[participant.Index]) continue;
            var distance = Math.Abs(definition.CellX - cellX) + Math.Abs(definition.CellZ - cellZ);
            if (distance >= bestDistance) continue;
            best = definition;
            bestDistance = distance;
        }
        if (best is null)
        {
            _lastRevivalBase[participant.Index] = -1;
            return (participant.Spawn, $"object {participant.Spawn.ObjectId}");
        }
        _lastRevivalBase[participant.Index] = best.Index;
        var rotation = best.Rotation & 3;
        var (offsetX, offsetZ) = rotation switch { 0 => (0, -10), 1 => (10, 0), 2 => (0, 10), _ => (-10, 0) };
        var place = participant.Spawn with
        {
            X = (ushort)Math.Clamp(best.CentreX + offsetX, 0, ushort.MaxValue),
            Z = (ushort)Math.Clamp(best.CentreZ + offsetZ, 0, ushort.MaxValue),
            Heading = (byte)(rotation * 2),
        };
        return (place, $"base {best.Index} ({place.X}/{place.Z})");
    }

    /// <summary>Event 22 command 73 to every client when a player's K.O. count passes a milestone.</summary>
    private void AnnounceKnockouts(int participant, Dictionary<long, List<byte[]>> outbound)
    {
        // Command 73 writes the line into the chat log.
        if (!AnnounceMilestones) return;
        if (Find(participant) is not { } player) return;
        while (_milestonesSent[participant] < KnockoutMilestones.Count &&
               _knockouts[participant] >= KnockoutMilestones[_milestonesSent[participant]])
        {
            var index = (ushort)(FirstMilestoneMessage + _milestonesSent[participant]);
            _milestonesSent[participant]++;
            foreach (var seat in PopulatedSeats(-1))
                Queue(outbound, seat.Participant, ArenaBattleCodec.BattleMessage(new ArenaBattleCodec.Events(), index, player.Spawn.ObjectId));
            ConsoleLog.Info($"Arena match {Id}: p{participant} ({player.Name}) passed {KnockoutMilestones[_milestonesSent[participant] - 1]} " +
                $"K.O.s; event 22 command 73 (table 33 #{index}) to every client (chat log).");
        }
    }
}
