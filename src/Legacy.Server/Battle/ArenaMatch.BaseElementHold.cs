using Legacy.Server.Configuration;
using Legacy.Server.Game;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    private static BaseElementCaptureTestingRule _baseElementCaptureRule = BaseElementCaptureTestingRule.Orb;

    /// <summary>The rule of every match created afterwards (set once at start).</summary>
    public static void UseBaseElementCaptureRule(BaseElementCaptureTestingRule rule) => _baseElementCaptureRule = rule;

    public static BaseElementCaptureTestingRule BaseElementCaptureRule => _baseElementCaptureRule;

    public const ushort BaseElementCommand = 31;

    private readonly BaseElementCaptureTestingRule _baseElementCapture = _baseElementCaptureRule;

    /// <summary>Event 22 command 31: base (at most 19) and element (0..6), then six zero arguments.</summary>
    public static ArenaBattleCodec.Events BaseElementEvent(ArenaBattleCodec.Events events, byte baseIndex, byte element) =>
        baseIndex < CampaignMeleeLayouts.MaximumBases && element <= 6
            ? events.Add((22, 7), (BaseElementCommand, 16), (baseIndex, 16), (element, 16), (0, 16), (0, 16), (0, 16), (0, 16), (0, 16), (0, 16))
            : throw new ArgumentOutOfRangeException(nameof(baseIndex));

    private byte StartElementOf(int baseIndex) => (byte)Math.Clamp(Rules.Bases[baseIndex].Affinity, 0, 6);

    private bool HoldsElement(int baseIndex) =>
        _baseElementCapture == BaseElementCaptureTestingRule.Fixed && baseIndex < Rules.Bases.Count && !Rules.Bases[baseIndex].IsSupply;

    /// <summary>After event 6 of a capture: the start element again, on every client and in the server's copy.</summary>
    private void HoldBaseElement(ArenaNpcField.BaseCapture capture, Dictionary<long, List<byte[]>> outbound)
    {
        if (!HoldsElement(capture.Index))
            return;
        var element = StartElementOf(capture.Index);
        var shown = BaseElements[capture.Index];
        BaseElements[capture.Index] = element;
        var seats = 0;
        foreach (var seat in PopulatedSeats(-1))
        {
            Queue(outbound, seat.Participant, BaseElementEvent(new ArenaBattleCodec.Events(), capture.Index, element));
            seats++;
        }
        AuthorityLine($"base {capture.Index} element held at {element}{(shown != element ? $" (the capture gave {shown})" : "")} " +
            $"(event 22 command 31 to {seats} seat(s)).");
    }

    /// <summary>A late seat's replayed captures: the start element after them, once a base.</summary>
    private void HoldReplayedElements(int sequence, List<byte[]> packets)
    {
        if (_baseElementCapture != BaseElementCaptureTestingRule.Fixed)
            return;
        var done = new bool[CampaignMeleeLayouts.MaximumBases];
        foreach (var entry in _captureLog)
        {
            if (entry.Base >= done.Length || done[entry.Base] || !HoldsElement(entry.Base))
                continue;
            done[entry.Base] = true;
            packets.Add(BaseElementEvent(new ArenaBattleCodec.Events(), entry.Base, StartElementOf(entry.Base)).Build(sequence));
        }
    }
}
