namespace Legacy.Server.Game;

/// <summary>The launch generations under battleProcess: separate.</summary>
public static partial class ArenaRoomRegistry
{
    /// <summary>The next generation is above <paramref name="floor"/> (the start's Unix time in ms); a higher one is kept.</summary>
    internal static void SeedGenerations(long floor)
    {
        var current = Interlocked.Read(ref _nextGeneration);
        while (current < floor)
        {
            var seen = Interlocked.CompareExchange(ref _nextGeneration, floor, current);
            if (seen == current)
                return;
            current = seen;
        }
    }
}
