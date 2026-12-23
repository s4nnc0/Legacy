namespace Legacy.Server.Battle;

public static partial class ArenaBattleCodec
{
    /// <summary>The largest owner event 88 carries: 0 nobody, 1 team 0, 2 team 1.</summary>
    public const byte BoundaryOwnerMaximum = 2;

    public static Events Boundary(Events events, byte marker, byte owner) =>
        owner <= BoundaryOwnerMaximum ? events.Add((88, 7), (marker, 8), (owner, 2))
            : throw new ArgumentOutOfRangeException(nameof(owner), $"event 88 takes owner 0..2 (owner {owner})");
}
