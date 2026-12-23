using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

/// <summary>The captures for a seat that populates after one.</summary>
public sealed partial class ArenaMatch
{
    private const int CaptureLogLimit = 256;

    private readonly List<(byte Base, byte Owner, ushort Capturer, byte Kept)> _captureLog = [];

    private void RecordCapture(ArenaNpcField.BaseCapture capture, ushort capturer)
    {
        if (_captureLog.Count < CaptureLogLimit)
            _captureLog.Add((capture.Index, capture.Owner, capturer, _urnsKept[capture.Index]));
    }

    /// <summary>Event 6 of every capture so far into <paramref name="packets"/>; false when there is none or one cannot go.</summary>
    private bool ReplayCaptures(int participant, int sequence, List<byte[]> packets)
    {
        if (_captureLog.Count == 0)
            return false;
        foreach (var entry in _captureLog)
        {
            var spawned = false;
            foreach (var other in Participants)
                if (other.Spawn.ObjectId == entry.Capturer)
                    spawned = !_down[other.Index] && (!_gone[other.Index] || other.Index == participant);
            if (!spawned)
            {
                ConsoleLog.Info($"Arena match {Id}: p{participant} populates after {_captureLog.Count} capture(s); the capturer " +
                    $"object {entry.Capturer} of base {entry.Base} is not on its client, so no capture is replayed.");
                return false;
            }
        }
        foreach (var entry in _captureLog)
            packets.Add(CampaignBattleCodec.BuildBaseState(sequence, entry.Base, entry.Owner, entry.Capturer, entry.Kept));
        ConsoleLog.Info($"Arena match {Id}: p{participant} populates after {_captureLog.Count} capture(s): event 6 replayed " +
            $"[{string.Join(", ", _captureLog.Select(entry => $"b{entry.Base}->{entry.Owner}"))}].");
        return true;
    }
}
