using Legacy.Server.Game;

namespace Legacy.Server.Battle;

/// <summary>
/// The units beside the players whose layout place the overview map's shared vision reads (<see cref="PlayerMapPlaces"/>).
/// </summary>
public sealed partial class ArenaMatch
{
    /// <summary>
    /// The units a place is kept of: the participants 0..7 (players and fill-ins), then the lieutenant of each (8 + master).
    /// </summary>
    private const int MapUnits = ArenaBattleCodec.RoleCount * 2;

    /// <summary>
    /// The layout object of a unit: a lieutenant's companion row, a player's or a fill-in's participant row (null: none).
    /// </summary>
    private ushort? MapObjectOf(int unit) =>
        unit >= ArenaBattleCodec.RoleCount ? _ltRow[unit - ArenaBattleCodec.RoleCount]?.ObjectId
        : Find(unit) is { } player ? player.Spawn.ObjectId
        : _fillIns is { } state && state.IsSeat[unit] ? Objects[unit].ObjectId : null;

    private bool IsFillInUnit(int unit) => unit < ArenaBattleCodec.RoleCount && _fillIns is { } state && state.IsSeat[unit];

    /// <summary>The seat's client has the unit now.</summary>
    private bool HoldsMapUnit(int viewer, int unit)
    {
        if (unit >= ArenaBattleCodec.RoleCount)
        {
            var master = unit - ArenaBattleCodec.RoleCount;
            return viewer % 2 == master % 2 && _ltPresent[master] && !_ltDown[master] && SeenBy(viewer, master);
        }
        if (IsFillInUnit(unit))
            return !_fillInDown[unit] && _fillIns!.Spawned[viewer * ArenaBattleCodec.RoleCount + unit];
        return !_gone[unit] && (!SpawnedRoleEvents || HoldsRole(viewer, unit) && !StandsWhileDown(unit));
    }

    /// <summary>
    /// The unit is in the first packet of the population answer: a player who is there and stands, a fill-in that stands.
    /// </summary>
    private bool InMapPopulation(int viewer, int unit) =>
        unit >= ArenaBattleCodec.RoleCount || IsFillInUnit(unit) ? HoldsMapUnit(viewer, unit) : !_gone[unit] && !_down[unit];

    /// <summary>A report of a fill-in's owner: C2S 25 (after its role 7: x 14, z 14) or an action (x 16, height 12, z 16).</summary>
    private void NoteMapFillIn(int place, ReadOnlySpan<byte> payload, ArenaBattleCodec.ClientEvent item)
    {
        if (item.Id == 25)
            NoteMapPlace(place, (int)ArenaBattleCodec.ReadBits(payload, item.BodyOffset + 7, 14) * 4,
                (int)ArenaBattleCodec.ReadBits(payload, item.BodyOffset + 21, 14) * 4, stopped: false);
        else if (item.Id is 10 or 11 or 12)
            NoteMapPlace(place, (int)ArenaBattleCodec.ReadBits(payload, item.BodyOffset + 7, 16),
                (int)ArenaBattleCodec.ReadBits(payload, item.BodyOffset + 35, 16), stopped: false);
    }

    /// <summary>A place that the owner's client reported for an NPC role, in half world units: a lieutenant's is kept.</summary>
    private void NoteMapNpc(ushort role, int x, int z)
    {
        if (MasterOfId(role) is >= 0 and < ArenaBattleCodec.RoleCount and var master)
            NoteMapPlace(ArenaBattleCodec.RoleCount + master, x, z, stopped: false);
    }

    /// <summary>A lieutenant's event 29, at its first appearance or its return: the place it stands at (authored units).</summary>
    private void NoteMapLieutenant(int master, CampaignMeleeObject place) => NoteMapReturn(ArenaBattleCodec.RoleCount + master, place);

    private void CountMapPlace(PlayerMapPlaces map, int unit)
    {
        map.Events++;
        if (unit >= ArenaBattleCodec.RoleCount)
            map.OfLieutenants++;
        else if (IsFillInUnit(unit))
            map.OfFillIns++;
    }
}
