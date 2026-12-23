namespace Legacy.Server.Battle;

/// <summary>
/// A fill-in's withdrawal to the client that owns its role: S2C event 15 with its layout object in the place of event 19, so the overview
/// map keeps it there after its first fall.
/// </summary>
public sealed partial class ArenaMatch
{
    /// <summary>
    /// A fill-in's withdrawal to its owner: event 15 is written (true), or the caller writes event 19 as to every other seat.
    /// </summary>
    private bool WithdrawFillInAtOwner(ArenaBattleCodec.Events events, int viewer, int place)
    {
        if (_playerMap is not { } map || !IsFillInUnit(place) || _fillIns!.Driver[place] != viewer)
            return false;
        ArenaBattleCodec.Rearm(events, Objects[place].ObjectId);
        map.OwnerRearms++;
        return true;
    }

    /// <summary>
    /// The same at the corpse report, then event 9 with the fill-in's last known place (none known: none goes out, the return carries one).
    /// </summary>
    private bool WithdrawFillInAtOwnersCorpse(ArenaBattleCodec.Events events, int viewer, int place, DateTimeOffset now)
    {
        if (!WithdrawFillInAtOwner(events, viewer, place))
            return false;
        AppendMapPlace(_playerMap!, events, viewer, place, now);
        return true;
    }

    /// <summary>A lieutenant's return.</summary>
    private void ForgetMapLieutenant(int master)
    {
        if (_playerMap is { } map)
            for (var viewer = 0; viewer < ArenaBattleCodec.RoleCount; viewer++)
                map.Sent[viewer * MapUnits + ArenaBattleCodec.RoleCount + master] = null;
    }

    /// <summary>The seat has reported since its population, so its client has the answer with the fill-ins' event 32.</summary>
    private bool FillInPlaceMayGo(int viewer) => _fillIns!.Armed[viewer];
}
