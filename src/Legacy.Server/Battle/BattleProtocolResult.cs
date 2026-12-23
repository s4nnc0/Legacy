namespace Legacy.Server.Battle;

public sealed record BattleProtocolResult(
    IReadOnlyList<byte[]> Packets,
    BattleAdmission? RetireSource,
    int DelayedPacketIndex,
    TimeSpan Delay)
{
    public static readonly BattleProtocolResult None = new([], null, -1, TimeSpan.Zero);
    public static BattleProtocolResult One(byte[] packet)
        => new([packet], null, -1, TimeSpan.Zero);
    public static BattleProtocolResult Aggregate(params byte[][] packets)
        => new(packets, null, -1, TimeSpan.Zero);
    public static BattleProtocolResult Many(IReadOnlyList<byte[]> packets)
        => new(packets, null, -1, TimeSpan.Zero);
    public static BattleProtocolResult Terminal(
        IReadOnlyList<byte[]> packets,
        int delayedPacketIndex,
        TimeSpan delay)
        => delayedPacketIndex >= 0 &&
           delayedPacketIndex < packets.Count &&
           delay > TimeSpan.Zero
            ? new(packets, null, delayedPacketIndex, delay)
            : throw new ArgumentOutOfRangeException(nameof(delayedPacketIndex));
    public static BattleProtocolResult Bootstrap(byte[] packet, BattleAdmission admission)
        => new([packet], admission, -1, TimeSpan.Zero);
}
