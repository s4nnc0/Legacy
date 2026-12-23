using Legacy.Server.Battle;
using Legacy.Server.Configuration;
using Legacy.Server.Persistence;
using Legacy.Server.World;

namespace Legacy.Server.Game;

public static class BlacksmithServices
{
    public static bool TryProcess(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, ClientWeaponCatalog weapons, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        // testing.progression retail: Modify, Repair, Activate and Remove Tempering, without Expert Grinding (a Forge's row).
        if (ProgressionRules.Retail) return Scenario.RetailBlacksmith.TryServices(session, packet, world, repository, weapons, out result);
        // Modify > Simple Modification 229 and Detailed Modification 228 (flag modify), ahead of Remove Tempering 235.
        if (CityBlacksmith.Rule.HasFlag(BlacksmithTestingRule.Modify) &&
            BlacksmithModify.TryProcess(session, packet, world, repository, weapons, out result))
            return true;
        // Expert Grinding 383 (testing.grinding blacksmith), ahead of Remove Tempering 235.
        if (BlacksmithGrinding.AtBlacksmith &&
            BlacksmithGrinding.TryProcess(session, packet, world, repository, weapons, out result))
            return true;
        // Repair > Repair Temper 319, Elemental Repair 320 and Max Temper Repair 457 (flag repair), ahead of Remove Tempering 235.
        if (CityBlacksmith.Rule.HasFlag(BlacksmithTestingRule.Repair) &&
            BlacksmithRepair.TryProcess(session, packet, world, repository, weapons, out result))
            return true;
        // Activate 108 (flag activate), ahead of Remove Tempering 235: the list of every copy, each row grey by its lock byte 0.
        if (CityBlacksmith.Rule.HasFlag(BlacksmithTestingRule.Activate) &&
            Scenario.RetailActivate.TryProcess(session, packet, world, repository, weapons, out result))
            return true;
        if (!CityBlacksmith.Rule.HasFlag(BlacksmithTestingRule.Remove))
            return false;
        return BlacksmithRemove.TryProcess(session, packet, world, repository, weapons, out result);
    }
}
