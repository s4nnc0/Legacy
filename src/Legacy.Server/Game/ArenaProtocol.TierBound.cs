namespace Legacy.Server.Game;

/// <summary>The battlefield tier of a 0803 configuration.</summary>
public static partial class ArenaProtocol
{
    /// <summary>The refusal of a 0803 whose tier is not one of the four, or null.</summary>
    private static string? TierRefusal(ArenaWireCodec.CreateSettings settings) =>
        settings.Tier > ArenaWireCodec.MusouTier
            ? $"tier {settings.Tier} at configuration wire 60 is not one of the four tiers 0..{ArenaWireCodec.MusouTier}"
            : null;
}
