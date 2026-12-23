namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    /// <summary>
    /// The columns of a seat's view counts: entries, then the exits by <see cref="ExitTier"/> (far, mid, near45, inner, fresh).
    /// </summary>
    internal const int ViewColumns = 6;

    /// <summary>The match's question before an exit of a view, made once (a method group gives a new delegate each time).</summary>
    private Func<int, ushort, bool>? _releaseAsk;

    /// <summary>
    /// Per seat the view's counts since the last view line (<see cref="ViewColumns"/> each); made at the first step under wide.
    /// </summary>
    private int[]? _viewWindow;

    private DateTimeOffset _nextViewLog;

    partial void SeatViewStep(int seat, DateTimeOffset now, bool population, ref ViewDelta delta)
    {
        if (!ViewsOn)
            return;
        if (population)
            _npcs.UseExitRelease(_releaseAsk ??= ReleaseReady);
        ViewLines(now);
        delta = _npcs.SeatViewDelta(seat, now, population);
        NoteView(seat, now, delta);
    }

    partial void WokenAtPopulation(ref IReadOnlyList<ArenaNpcGroup> woken)
    {
        if (!ViewsOn)
            return;
        woken = _npcs.TakeWoken();
    }

    /// <summary>A seat's step in its view counts: the groups that entered, the groups that left by their tier.</summary>
    private void NoteView(int seat, DateTimeOffset now, ViewDelta delta)
    {
        if (seat is < 0 or >= ArenaBattleCodec.RoleCount)
            return;
        if (_viewWindow is null)
        {
            _viewWindow = new int[ArenaBattleCodec.RoleCount * ViewColumns];
            _nextViewLog = now + TrafficLogInterval;
        }
        var at = seat * ViewColumns;
        _viewWindow[at] += delta.Entering.Count;
        var leaving = delta.Leaving;
        for (var index = 0; index < leaving.Count; index++)
            if (leaving[index].Tier is >= ExitTier.Far and <= ExitTier.Fresh)
                _viewWindow[at + 1 + (int)leaving[index].Tier]++;
    }

    /// <summary>
    /// The view lines when their 30 s are up (queued under the match lock, written by the Tick after it): one per seat whose view holds a
    /// group or counted one; the counts start again.
    /// </summary>
    private List<string>? ViewLines(DateTimeOffset now)
    {
        if (_viewWindow is not { } window || now < _nextViewLog)
            return null;
        _nextViewLog = now + TrafficLogInterval;
        var lines = new List<string>();
        for (var seat = 0; seat < ArenaBattleCodec.RoleCount; seat++)
        {
            var at = seat * ViewColumns;
            var held = _npcs.ViewHeldCountOf(seat);
            var any = held > 0;
            for (var column = 0; column < ViewColumns && !any; column++)
                any = window[at + column] != 0;
            if (!any)
                continue;
            var line = $"view p{seat}: held {held}, entries {window[at]}, exits <45 {window[at + 1 + (int)ExitTier.Inner]}, " +
                $"45-84 {window[at + 1 + (int)ExitTier.Near45] + window[at + 1 + (int)ExitTier.Mid]}, far {window[at + 1 + (int)ExitTier.Far]}, " +
                $"fresh {window[at + 1 + (int)ExitTier.Fresh]}, reserve {_npcs.ViewReserveOf(seat)}";
            FieldLog(line);
            lines.Add(line);
        }
        Array.Clear(window);
        return lines;
    }
}
