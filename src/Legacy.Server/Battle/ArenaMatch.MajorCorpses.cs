namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    /// <summary>
    /// [seat × <see cref="SweepEnd"/>]: when the seat's record was kept dead on a client that frees it itself; default for none.
    /// </summary>
    private DateTimeOffset[]? _majorCorpseAt;

    /// <summary>
    /// [seat × <see cref="SweepEnd"/>]: the world id of the member whose record is kept there (its C2S 17 names it through the seat's
    /// view).
    /// </summary>
    private ushort[]? _majorCorpseId;

    /// <summary>
    /// A member's S2C 7 went to the seat by its role <paramref name="local"/> (<see cref="NoteDeadRecord"/>, its bounds checked): whether
    /// the seat's record is kept dead.
    /// </summary>
    private bool MajorCorpse(int seat, ushort id, byte local, ushort objectId, bool dead)
    {
        var slot = seat * SweepEnd + local;
        if (dead || objectId >= ViewObjects || !_npcs.MajorTimedObject(objectId))
        {
            if (_majorCorpseAt is { } kept)
                kept[slot] = default;
            return dead;
        }
        (_majorCorpseAt ??= new DateTimeOffset[ArenaBattleCodec.RoleCount * SweepEnd])[slot] = _clock();
        (_majorCorpseId ??= new ushort[ArenaBattleCodec.RoleCount * SweepEnd])[slot] = id;
        return true;
    }

    /// <summary>
    /// The seat's C2S 17 for the member <paramref name="id"/> (its role read back through the seat's view, which keeps a fallen member's
    /// role for its quarantine).
    /// </summary>
    private void MajorCorpseGone(int seat, ushort id)
    {
        if (_majorCorpseAt is not { } kept || _majorCorpseId is not { } ids || seat is < 0 or >= ArenaBattleCodec.RoleCount)
            return;
        for (var role = SweepFirst; role < SweepEnd; role++)
        {
            var slot = seat * SweepEnd + role;
            if (kept[slot] == default || ids[slot] != id)
                continue;
            kept[slot] = default;
            if (_deadRecords is { } records)
                records[slot] = 0;
        }
    }

    /// <summary>
    /// Before the seat's dead records are read: the marks of corpses that fell <see cref="DropHoldLimit"/> or more ago go.
    /// </summary>
    private void ExpireMajorCorpses(int seat)
    {
        if (_majorCorpseAt is not { } kept || seat is < 0 or >= ArenaBattleCodec.RoleCount)
            return;
        var now = _clock();
        for (var role = SweepFirst; role < SweepEnd; role++)
        {
            var slot = seat * SweepEnd + role;
            if (kept[slot] == default || now - kept[slot] < DropHoldLimit)
                continue;
            kept[slot] = default;
            if (_deadRecords is { } records)
                records[slot] = 0;
        }
    }
}
