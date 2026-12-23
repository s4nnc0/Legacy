using System.Text;
using Legacy.Server.Battle;
using Legacy.Server.Configuration;

namespace Legacy.Server.Game;

public static partial class LieutenantCatalog
{
    /// <summary>Whether task 7 of this room lists the House animals.</summary>
    public static bool AnimalsIn(ArenaRoomRegistry.Room room)
    {
        ArgumentNullException.ThrowIfNull(room);
        return LieutenantBlock.GateRule == LieutenantGateTestingRule.Off ||
            PvpKind.ForRoomMode(room.Mode)?.BattleMode == PvpKind.Melee.BattleMode && room.Map != 20;
    }

    /// <summary>A House animal's type.</summary>
    public static bool IsAnimalType(byte type)
    {
        foreach (var animal in Animals)
            if (animal.Type == type)
                return true;
        return false;
    }

    /// <summary>The records task 7 of a room offers, for its log line: index and name, entry 3 with the seat's weapon.</summary>
    private static string OfferedLine(bool animals, ushort seatWeapon)
    {
        var offered = Offered(animals);
        var line = new StringBuilder().Append(offered.Count).Append(" offered:");
        for (var index = 0; index < offered.Count; index++)
            line.Append(index == 0 ? " " : ", ").Append(offered[index].Index).Append(' ').Append(offered[index].Name);
        return line.Append(" (3 with weapon ").Append(WeaponFor(3, seatWeapon)).Append("; lent).").ToString();
    }
}
