using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

/// <summary>The Musou request and the hold after the Musou finish.</summary>
public sealed partial class ArenaMatch
{
    public const byte MusouFinishEvent = 43;
    private int _musouRequestTrace;

    /// <summary>C2S 28: event 64 only for a living player whose gauge is idle and full.</summary>
    private void AnswerMusouRequest(int participant, Seat seat, ArenaBattleCodec.Events own)
    {
        var gauge = seat.Musou;
        var approved = gauge is { Active: false, Maximum: > 0 } && gauge.Value == gauge.Maximum && !_down[participant];
        if (approved)
            ArenaBattleCodec.ApproveMusou(own);
        if (_musouRequestTrace++ < 200)
            ConsoleLog.Info($"Arena match {Id}: p{participant} Musou request (C2S 28): {(approved ? "approved (event 64)" : "refused")}, " +
                $"gauge {gauge?.Value.ToString() ?? "-"}/{gauge?.Maximum.ToString() ?? "-"}" +
                $"{(gauge is { Active: true } ? ", Musou running" : "")}{(_down[participant] ? ", down" : "")}.");
    }

    /// <summary>Every C2S 43 of a report gets event 90 in the same reply, so the client's hold ends at once.</summary>
    private void ReleaseMusouHolds(int participant, IReadOnlyList<ArenaBattleCodec.ClientEvent> events, ArenaBattleCodec.Events own)
    {
        foreach (var item in events)
        {
            if (item.Id != MusouFinishEvent)
                continue;
            ArenaBattleCodec.ReleaseMusouHold(own);
            if (_musouRequestTrace++ < 200)
                ConsoleLog.Info($"Arena match {Id}: p{participant} Musou finish (C2S 43): event 90 ends the hold.");
        }
    }
}
