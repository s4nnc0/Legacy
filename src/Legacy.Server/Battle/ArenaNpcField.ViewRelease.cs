namespace Legacy.Server.Battle;

public sealed partial class ArenaNpcField
{
    /// <summary>The match's answer (seat, layout object): true lets the group leave the seat's view now.</summary>
    private Func<int, ushort, bool>? _exitRelease;

    /// <summary>
    /// Under wide: each exit of a seat's view is asked to <paramref name="release"/> first (called under the match's lock, in the view's
    /// step).
    /// </summary>
    internal void UseExitRelease(Func<int, ushort, bool> release)
    {
        if (ViewsOn)
            _exitRelease = release;
    }

    /// <summary>
    /// Whether the seat's view lets the object's group go now: the match's answer; always without the views or without one.
    /// </summary>
    private bool ExitReleased(int seat, ushort objectId) => !ViewsOn || _exitRelease is not { } release || release(seat, objectId);

    /// <summary>The groups a seat's view holds now (the match's view line).</summary>
    internal int ViewHeldCountOf(int seat) => seat is >= 0 and < ViewSeats && _viewStates[seat] is { } state ? state.Held.Count : 0;

    /// <summary>The seat's reserve of free roles as its last step left it (the match's view line; 0 without the reserve).</summary>
    internal int ViewReserveOf(int seat) => ReserveOf(seat);
}
