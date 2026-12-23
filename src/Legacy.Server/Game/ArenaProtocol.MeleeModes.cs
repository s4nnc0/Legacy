using Legacy.Server.Diagnostics;

namespace Legacy.Server.Game;

/// <summary>Quick Melee under <see cref="MeleeObjectives"/>.</summary>
public static partial class ArenaProtocol
{
    /// <summary>The 0817 entries: battles and recruiting rooms of each category; All counts every room.</summary>
    private static QuickMeleeWireCodec.TypeEntry[] QuickEntries(IReadOnlyCollection<ArenaRoomRegistry.Room> rooms) =>
        Enumerable.Range(0, QuickMeleeWireCodec.TypeCount).Select(type =>
        {
            var chosen = type == QuickMeleeWireCodec.All
                ? rooms.ToArray()
                : rooms.Where(room => QuickCategoryOf(room) == type).ToArray();
            var recruiting = (ushort)Math.Min(chosen.Count(room => room.Phase == ArenaRoomRegistry.RoomPhase.Open), ushort.MaxValue);
            var battles = (ushort)Math.Min(chosen.Length - recruiting, ushort.MaxValue);
            return new QuickMeleeWireCodec.TypeEntry((byte)type, battles, recruiting);
        }).ToArray();

    /// <summary>The fullest open room of the category the Force can still enter, then the oldest; All takes any category.</summary>
    private static ArenaRoomRegistry.Room? QuickRoom(byte type, byte force) =>
        ArenaRoomRegistry.Snapshot(candidate => candidate.Phase == ArenaRoomRegistry.RoomPhase.Open &&
                QuickVisible(candidate, force) && HasPlace(candidate, force) &&
                (type == QuickMeleeWireCodec.All || QuickCategoryOf(candidate) == type))
            .OrderByDescending(candidate => candidate.Members().Count).ThenBy(candidate => candidate.Id).FirstOrDefault();

    private static byte? QuickCategoryOf(ArenaRoomRegistry.Room room) =>
        MeleeObjectives.CategoryOf(room.Configuration[ArenaWireCodec.VictoryConditionOffset]);

    private static void LogQuickTypes(GameSessionContext session, int target, byte mode, byte force,
        IReadOnlyList<QuickMeleeWireCodec.TypeEntry> entries) =>
        ConsoleLog.Info($"Game[{session.ConnectionId}] Quick Melee 0817 of 0x{target:X8} (mode {mode}) for Force {force}, melee modes " +
            $"{MeleeObjectives.Rule}: " + string.Join(", ", entries.Select(entry =>
                $"{QuickTypeName(entry.Type)} {entry.Battles} battle(s) {entry.Recruiting} recruiting")) + ".");

    private static string QuickTypeName(byte type) => type switch
    {
        QuickMeleeWireCodec.Capture => "Capture",
        QuickMeleeWireCodec.Defeat => "Defeat",
        QuickMeleeWireCodec.Confront => "Confront",
        QuickMeleeWireCodec.Search => "Search",
        QuickMeleeWireCodec.Destroy => "Destroy",
        _ => "All",
    };
}
