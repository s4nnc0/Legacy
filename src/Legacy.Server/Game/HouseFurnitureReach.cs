using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;

namespace Legacy.Server.Game;

/// <summary>How many pieces of a House the client's choice of a click target can meet at once.</summary>
public static class HouseFurnitureReach
{
    /// <summary>The entries of the client's array.</summary>
    public const int ClientEntries = 170;

    /// <summary>The targets a House may have around one place: the array less the five exits of the House and five in reserve.</summary>
    public const int MostInReach = 160;

    /// <summary>The side of the square that holds the stored positions of all targets within the reach of one place.</summary>
    public const int Span = 150;

    /// <summary>The span of the lines about refused layouts: 10 in 10 s.</summary>
    internal static readonly FaultLineBudget Lines = new(10, TimeSpan.FromSeconds(10));

    /// <summary>Whether a template is a click target: 45 of the 306 of LoadData/4003/0000.bin, and any number outside them.</summary>
    public static bool IsTarget(ushort template) => template is 0 or (>= 1 and <= 6) or (>= 8 and <= 15) or (>= 42 and <= 50) or
        (>= 59 and <= 68) or (>= 75 and <= 78) or (>= 221 and <= 226) or 285 or 286 or > 306;

    public static bool Fits(IReadOnlyCollection<HouseFurnitureItem> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count <= MostInReach)
            return true;
        var placed = rows.Where(row => row.Orientation != HouseFurnitureItem.StoredOrientation && IsTarget(row.TemplateId))
            .Select(row => (X: (int)row.X, Z: (int)row.Z)).OrderBy(place => place.X).ToArray();
        var depths = new int[placed.Length];
        // The fullest square can be moved until a piece stands on its left side and one on its near side.
        for (var left = 0; left + MostInReach < placed.Length; left++)
        {
            var count = 0;
            for (var right = left; right < placed.Length && placed[right].X - placed[left].X <= Span; right++)
                depths[count++] = placed[right].Z;
            if (count <= MostInReach)
                continue;
            Array.Sort(depths, 0, count);
            for (var near = 0; near + MostInReach < count; near++)
                if (depths[near + MostInReach] - depths[near] <= Span)
                    return false;
        }
        return true;
    }

    /// <summary><see cref="Fits"/> for a layout about to be saved: a refusal writes one line and the upload is answered with -1.</summary>
    internal static bool Saves(GameSessionContext session, IReadOnlyList<HouseFurnitureItem> rows)
    {
        if (Fits(rows))
            return true;
        if (Lines.Admit($"Game[{session.ConnectionId}] House layout of character {session.CharacterId} not saved: more than {MostInReach} " +
                $"pieces the client can click on within {Span} of one another, and its target list holds {ClientEntries}.") is { } line)
            ConsoleLog.Warning(line);
        return false;
    }
}
