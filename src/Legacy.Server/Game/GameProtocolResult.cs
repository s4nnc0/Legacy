namespace Legacy.Server.Game;

public sealed record GameOutboundFrame(IReadOnlyList<byte[]> Packets, TimeSpan Delay)
{
    // Checked under the send lock after a delay, so cancelled/replaced room countdowns cannot emit an obsolete endpoint/start pair.
    public Func<bool>? CanSend { get; init; }
    // Called under the send lock right after the frame was written (never when CanSend refused it).
    public Action? AfterWrite { get; init; }
    public CancellationToken Cancellation { get; init; }
    public static GameOutboundFrame One(byte[] packet) => new([packet], TimeSpan.Zero);
    public static GameOutboundFrame Aggregate(params byte[][] packets)
        => new(packets, TimeSpan.Zero);
    public static GameOutboundFrame Delayed(TimeSpan delay, params byte[][] packets)
        => delay > TimeSpan.Zero
            ? new(packets, delay)
            : throw new ArgumentOutOfRangeException(nameof(delay));
}

public sealed record GameProtocolResult(IReadOnlyList<GameOutboundFrame> Frames)
{
    public static readonly GameProtocolResult None = new([]);
    public static GameProtocolResult One(byte[] packet) => new([GameOutboundFrame.One(packet)]);
    public static GameProtocolResult Aggregate(params byte[][] packets)
        => new([GameOutboundFrame.Aggregate(packets)]);
}
