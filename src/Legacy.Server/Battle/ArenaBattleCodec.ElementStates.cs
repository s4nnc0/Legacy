namespace Legacy.Server.Battle;

public static partial class ArenaBattleCodec
{
    /// <summary>S2C event 40: an actor's element state as its owner's client tells it.</summary>
    public const int ElementStateRelayEvent = 40;

    /// <summary>Event 40: role 7 bits (read up to 0x7F), state 2 bits (up to 3): bit 0 burning, bit 1 frozen.</summary>
    public static Events ElementState(Events events, byte role, uint state) =>
        events.Add((ElementStateRelayEvent, 7), (role, 7), (state, 2));
}
