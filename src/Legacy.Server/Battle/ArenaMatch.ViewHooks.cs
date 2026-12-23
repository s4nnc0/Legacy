namespace Legacy.Server.Battle;

/// <summary>The seats' views of the world's groups (testing.npcViews wide), the match's side.</summary>
public sealed partial class ArenaMatch
{
    /// <summary>The layout objects a client names: 10 bits, at most 0x2FF.</summary>
    internal const int ViewObjects = 0x300;

    /// <summary>Per seat and layout object: the seat's client was sent S2C 15 since the group's leader last fell.</summary>
    private bool[]? _had15;

    /// <summary>Each seat holds only the groups of its own view (<see cref="NpcViewsPhase.Wide"/>, the match's field).</summary>
    private bool ViewsOn => _npcs.ViewsOn;

    /// <summary>
    /// Whether a seat is to hold the group: false while the seat's owner of it waits for its heir's C2S 7; unchanged under a phase without
    /// views.
    /// </summary>
    partial void HandoverPending(int seat, ushort id, ref bool pending);

    /// <summary>
    /// The object events of the step for a seat that does not hold the group (S2C 63, 20, 15), first in its list; nothing under a phase
    /// without views.
    /// </summary>
    partial void ObjectEventsForSeat(int seat, int sequence, List<byte[]> packets);

    /// <summary>
    /// The object events of a seat's population (S2C 63 and 20 for the groups it does not hold); nothing under a phase without views.
    /// </summary>
    partial void PopulateObjectEvents(int seat, int sequence, List<byte[]> packets);

    /// <summary>
    /// The distance from the seat's own player to the nearest living member of the id's group; unchanged under a phase without views.
    /// </summary>
    partial void RoleDistanceToSeat(ushort id, int seat, ref int distance);

    /// <summary>
    /// Whether the seat's client was sent S2C 15 for the object since its group's leader last fell (false under a phase without views).
    /// </summary>
    private bool Had15(int seat, ushort objectId)
    {
        if (!ViewsOn)
            return false;
        CheckHad15(seat, objectId);
        return _had15 is { } table && table[seat * ViewObjects + objectId];
    }

    /// <summary>The seat's client is sent S2C 15 for the object (nothing under a phase without views).</summary>
    private void MarkHad15(int seat, ushort objectId)
    {
        if (!ViewsOn)
            return;
        CheckHad15(seat, objectId);
        (_had15 ??= new bool[ArenaBattleCodec.RoleCount * ViewObjects])[seat * ViewObjects + objectId] = true;
    }

    /// <summary>A new population of the seat (its client's records and objects are the new scene's): no S2C 15 stands for it.</summary>
    private void ForgetHad15(int seat)
    {
        if (!ViewsOn)
            return;
        if (seat is < 0 or >= ArenaBattleCodec.RoleCount)
            throw new ArgumentOutOfRangeException(nameof(seat));
        if (_had15 is { } table)
            Array.Clear(table, seat * ViewObjects, ViewObjects);
    }

    /// <summary>The group's leader fell again: no seat's S2C 15 for the object stands.</summary>
    private void ForgetHad15Object(ushort objectId)
    {
        if (!ViewsOn)
            return;
        if (objectId >= ViewObjects)
            throw new ArgumentOutOfRangeException(nameof(objectId));
        if (_had15 is not { } table)
            return;
        for (var seat = 0; seat < ArenaBattleCodec.RoleCount; seat++)
            table[seat * ViewObjects + objectId] = false;
    }

    private static void CheckHad15(int seat, ushort objectId)
    {
        if (seat is < 0 or >= ArenaBattleCodec.RoleCount)
            throw new ArgumentOutOfRangeException(nameof(seat));
        if (objectId >= ViewObjects)
            throw new ArgumentOutOfRangeException(nameof(objectId));
    }
}
