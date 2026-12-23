using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

/// <summary>
/// The rows of the loading screen under testing.loadingRows ready (<see cref="LoadingRows"/>): which seat has loaded and who is told.
/// </summary>
public sealed partial class ArenaMatch
{
    /// <summary>
    /// By participant, the seat whose 02:04 was taken, and the seat whose 02:06 answer had the rows; null until the first.
    /// </summary>
    private Seat?[]? _loadedSeat, _rowsSeat;

    /// <summary>Whether a mark was ever set.</summary>
    internal bool LoadingRowsNoted => _loadedSeat is not null || _rowsSeat is not null;

    /// <summary>02:06 of a seat, after its bind: one 64:05 for every other seat that has loaded; later ones are pushed to it.</summary>
    internal IReadOnlyList<byte[]> LoadingRowsFor(int participant, BattleSessionContext session)
    {
        List<byte[]>? rows = null;
        List<int>? shown = null;
        lock (_gate)
        {
            if (Outcome is not null || _seats[participant] is not { Connected: true } seat || !ReferenceEquals(seat.Session, session))
                return [];
            (_rowsSeat ??= new Seat?[ArenaBattleCodec.RoleCount])[participant] = seat;
            for (var other = 0; other < ArenaBattleCodec.RoleCount; other++)
            {
                if (other == participant || _seats[other] is not { Connected: true } loaded || !ReferenceEquals(_loadedSeat?[other], loaded))
                    continue;
                (rows ??= []).Add(LoadingRows.BuildReady(other));
                (shown ??= []).Add(other);
            }
        }
        if (rows is null)
            return [];
        ConsoleLog.Info($"Arena match {Id}: loading screen of p{participant}: 64:05 for {Seats(shown!)}, loaded before it.");
        return rows;
    }

    /// <summary>02:04 of a seat, once it was taken: one 64:05 for it to every other seat on the loading screen.</summary>
    internal void ShowLoadingRow(int participant, BattleSessionContext session)
    {
        List<int>? told = null;
        lock (_gate)
        {
            if (Outcome is not null || _seats[participant] is not { Connected: true } seat || !ReferenceEquals(seat.Session, session))
                return;
            (_loadedSeat ??= new Seat?[ArenaBattleCodec.RoleCount])[participant] = seat;
            var outbound = new Dictionary<long, List<byte[]>>();
            for (var other = 0; other < ArenaBattleCodec.RoleCount; other++)
            {
                if (other == participant || !OnLoadingScreen(other))
                    continue;
                Queue(outbound, other, [LoadingRows.BuildReady(participant)]);
                (told ??= []).Add(other);
            }
            Flush(outbound);
        }
        if (told is not null)
            ConsoleLog.Info($"Arena match {Id}: p{participant} has loaded: 64:05 to {Seats(told)}, still loading.");
    }

    /// <summary>The seat's 02:06 answer had its rows, its own 02:04 is not in yet, and it is connected.</summary>
    private bool OnLoadingScreen(int participant) =>
        _seats[participant] is { Connected: true, Populated: false } seat &&
        ReferenceEquals(_rowsSeat?[participant], seat) && !ReferenceEquals(_loadedSeat?[participant], seat);

    private static string Seats(List<int> participants) => string.Join(", ", participants.Select(item => $"p{item}"));
}
