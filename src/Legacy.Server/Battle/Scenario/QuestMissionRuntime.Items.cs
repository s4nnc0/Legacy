using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle.Scenario;

/// <summary>
/// The items of quest 574's battle (<see cref="BattleItemField"/>, <see cref="RetailItemDrops"/>): the client makes an item only from S2C
/// event 41, and CAPF 741 and its scene hold none, so every flask comes from a fall.
/// </summary>
internal sealed partial class QuestMissionRuntime
{
    /// <summary>At most this many lines of drops and pickups a battle.</summary>
    internal const int ItemTraceLines = 60;

    private readonly BattleItemField _items = new();
    private readonly ushort[] _placeX = new ushort[128];
    private readonly ushort[] _placeZ = new ushort[128];
    private readonly bool[] _placed = new bool[128];
    private bool _placeWarned;
    private int _itemLines;

    /// <summary>The battle's items, its ring and its counters.</summary>
    internal BattleItemField Items => _items;

    /// <summary>The captains' rolls: roll(n) gives 0..n − 1.</summary>
    internal Func<int, int> ItemRoll { get; set; } = Random.Shared.Next;

    /// <summary>Falls that dropped at a CAPF place for want of a reported one.</summary>
    internal int UnplacedDrops { get; private set; }

    /// <summary>The motion the client reports for a role (events 10 / 11 / 12, action units: CAPF × 50).</summary>
    internal void ObserveMotion(byte role, ushort x, ushort z)
    {
        if (role >= 128)
            return;
        _placeX[role] = x;
        _placeZ[role] = z;
        _placed[role] = true;
    }

    /// <summary>
    /// Client event 18: event 42 for the player's own role (0) when the slot holds an item within reach; the item's kind, or 0 (nothing
    /// sent).
    /// </summary>
    internal byte TryPickup(byte role, byte slot, ushort x, ushort z, int sequence, List<byte[]> packets)
    {
        var bound = _begun && !Terminal && role == TutorialStageCodec.PlayerRole;
        var kind = _items.TryPickup(role, bound, slot, x, z, sequence, packets);
        // 546: the crates' items and the boxes (QuestMissionRuntime.Obtaining.cs).
        if (IsItems && kind != 0)
            ItemsAfterPickup(kind, sequence, packets);
        if (kind == RetailItemDrops.BunKind && _life[TutorialStageCodec.PlayerRole] > 0)
            _life[TutorialStageCodec.PlayerRole] = (ushort)Math.Min(TutorialStageCodec.InitialHealth, _life[TutorialStageCodec.PlayerRole] +
                PveDamage.ToServer(RetailItemDrops.BunLife, TutorialStageCodec.InitialHealth, TutorialPlayerHealth.NativeMaximum));
        if (_itemLines < ItemTraceLines)
        {
            _itemLines++;
            ConsoleLog.Info($"{_retailTag} quest {_battle.Task} pickup: role {role} slot {slot} at ({x}, {z}) -> kind {kind} " +
                $"({(kind == 0 ? "refused" : "event 42")}); flasks {_items.Flasks}, Life {_life[TutorialStageCodec.PlayerRole]}.");
        }
        return kind;
    }

    /// <summary>The drop of a fallen body (<see cref="TryHit"/>, right after its K.O.): only a leader fielded after phase 0.</summary>
    private void DropOnFall(byte role, int sequence, List<byte[]> packets)
    {
        // No roll once the end began (the player's blows still count after the goal until the grade).
        if (_member[role] || role is < FirstEnemyRole or > LastEnemyRole || _phaseOf[role] == QuestPhase.Opening || Ending != QuestEnding.None)
            return;
        // 545: a base's garrison drops nothing (the base captains nothing; the officers and the squads' leaders roll).
        if (_phaseOf[role] == QuestPhase.Garrison)
            return;
        // 546: a training officer's box or two meat buns at its place (QuestMissionRuntime.Obtaining.cs); the squads roll as 574's.
        if (IsItems && QuestItemsCapf.IsTrainingOfficer(_objectOf[role]))
        {
            var (atX, atZ) = ItemsPlaceOf(role);
            ItemsDrop(role, atX, atZ, sequence, packets);
            return;
        }
        var kind = RetailItemDrops.CaptainKind(ItemRoll(RetailItemDrops.CaptainRoll));
        if (kind == 0)
            return;
        // A city quest's squads: their own CAPF rows (QuestMissionRuntime.City.cs).
        if (IsCity)
        {
            CityDrop(role, kind, sequence, packets);
            return;
        }
        // A Courtyard quest's squads: their own CAPF rows (QuestMissionRuntime.Courtyard.cs).
        if (IsCourtyard)
        {
            CourtyardDrop(role, kind, sequence, packets);
            return;
        }
        int x, z;
        if (_placed[role])
            (x, z) = (_placeX[role], _placeZ[role]);
        else
        {
            // 545's objects share their ids with 574's (516..553): its own rows (QuestBasesCapf.cs).
            var row = IsBases && QuestBasesCapf.TryRow(_objectOf[role], out var bases) ? bases
                // 546's objects share their ids with 574's as well (QuestItemsCapf.cs).
                : IsItems && QuestItemsCapf.TryRow(_objectOf[role], out var items) ? items : RowOf(_objectOf[role]);
            (x, z) = (row.X * QuestBattleCodec.WorldPerCapf, row.Z * QuestBattleCodec.WorldPerCapf);
            UnplacedDrops++;
            if (!_placeWarned)
            {
                _placeWarned = true;
                ConsoleLog.Warning($"{_retailTag} quest {_battle.Task} drop: role {role} (object {_objectOf[role]}) has no reported place; " +
                    "its item lies at the object's CAPF place.");
            }
        }
        var dropped = _items.TrySpawn(kind, x, z, Elapsed, sequence, packets);
        if (_itemLines < ItemTraceLines)
        {
            _itemLines++;
            ConsoleLog.Info($"{_retailTag} quest {_battle.Task} drop: role {role} (prototype {_prototypeOf[role]}, object {_objectOf[role]}, {Phase}) " +
                $"-> kind {kind} at ({x}, {z}){(dropped ? "" : ": no free slot")}.");
        }
    }

    /// <summary>The CAPF row of an object of this battle.</summary>
    private static QuestBattleCapf.Row RowOf(ushort authoredObject)
    {
        foreach (var rows in new[] { QuestBattleCapf.Opening, QuestBattleCapf.Officers, QuestBattleCapf.Troops })
            foreach (var row in rows)
                if (row.Object == authoredObject)
                    return row;
        return QuestBattleCapf.Player;
    }
}
