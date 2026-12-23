using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

/// <summary>Every other player's Musou as each client holds it.</summary>
public sealed partial class ArenaMatch
{
    public static readonly TimeSpan MirrorInterval = TimeSpan.FromMilliseconds(250);

    /// <summary>The value the other clients hold for each participant's gauge.</summary>
    private readonly int[] _mirroredMusou = new int[ArenaBattleCodec.RoleCount];
    private readonly DateTimeOffset[] _mirroredAt = new DateTimeOffset[ArenaBattleCodec.RoleCount];
    private int _mirrorEvents;

    private void MirrorGauges(DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        ArenaBattleCodec.Events?[]? toViewer = null;
        foreach (var owner in PopulatedSeats(-1))
        {
            var p = owner.Participant;
            if (owner.Musou is not { } gauge || gauge.Active || _down[p] || _gone[p])
                continue;
            var value = gauge.Value;
            if (value == _mirroredMusou[p])
                continue;
            var rising = value > _mirroredMusou[p] && value < gauge.Maximum;
            if (rising && now - _mirroredAt[p] < MirrorInterval)
                continue;
            _mirroredMusou[p] = value;
            _mirroredAt[p] = now;
            foreach (var viewer in PopulatedSeats(p))
            {
                toViewer ??= new ArenaBattleCodec.Events?[ArenaBattleCodec.RoleCount];
                if (SpawnedRoleEvents) { if (AppendGauge(toViewer[viewer.Participant] ??= new ArenaBattleCodec.Events(), viewer.Participant, p, value)) _mirrorEvents++; continue; }
                ArenaBattleCodec.Musou(toViewer[viewer.Participant] ??= new ArenaBattleCodec.Events(),
                    ArenaBattleCodec.RoleOf(viewer.Participant, p), value);
                _mirrorEvents++;
            }
        }
        if (toViewer is null)
            return;
        for (var viewer = 0; viewer < toViewer.Length; viewer++)
            if (toViewer[viewer] is { } events)
                Queue(outbound, viewer, events);
    }

    /// <summary>Event 38 of every other spawned player's gauge for a seat that populates (its copies start at 0).</summary>
    private List<byte[]> LateGauges(int participant, int sequence)
    {
        var events = new ArenaBattleCodec.Events();
        foreach (var other in PopulatedSeats(participant))
        {
            var p = other.Participant;
            if (other.Musou is not { Value: > 0 } gauge || _down[p] || _gone[p])
                continue;
            ArenaBattleCodec.Musou(events, ArenaBattleCodec.RoleOf(participant, p), gauge.Value);
        }
        return events.Count > 0 ? [events.Build(sequence)] : [];
    }

    private void LogMirrorSummary()
    {
        if (_mirrorEvents > 0)
            ConsoleLog.Info($"Arena match {Id}: Musou mirror: {_mirrorEvents} event 38 for other players' gauges.");
    }

    public int MirroredMusouOf(int participant) { lock (_gate) return _mirroredMusou[participant]; }
}
