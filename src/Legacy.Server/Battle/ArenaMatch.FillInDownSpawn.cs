using System.Text;

namespace Legacy.Server.Battle;

/// <summary>
/// A fill-in that is down when a seat populates is left out of that seat's population, as a participant that is down is
/// (<see cref="PopulateLocked"/>).
/// </summary>
public sealed partial class ArenaMatch
{
    /// <summary>At a seat's population: true for a fill-in that is down (no event 32 to that seat, the place not spawned there).</summary>
    private bool FillInDownAtPopulation(int place, StringBuilder line)
    {
        if (!_fillInDown[place])
            return false;
        line.Append(line.Length == 0 ? "" : ", ").Append($"p{place} down (its event 32 at its return)");
        return true;
    }

    /// <summary>At a fill-in's return: the seat sent its event 32 now holds the place (its owner's events may follow).</summary>
    private static void FillInSpawnedAtReturn(FillInState state, int viewer, int place) =>
        state.Spawned[viewer * ArenaBattleCodec.RoleCount + place] = true;
}
