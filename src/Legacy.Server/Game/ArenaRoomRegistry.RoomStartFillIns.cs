using Legacy.Server.Configuration;

namespace Legacy.Server.Game;

/// <summary>
/// What the client does with the fill-ins of a room that counted down with one team, said in a second start line beside the Room start
/// line.
/// </summary>
public static partial class ArenaRoomRegistry
{
    /// <summary>The second Room start line, or null (bothTeams, fillIns off, or fillInBattles melee).</summary>
    public static string? RoomStartFillInLine(RoomStartTestingRule rule, FillInTestingRule fillIns, FillInCombatTestingRule fillInCombat,
        FillInHitTestingRule fillInHit, FillInBattlesTestingRule fillInBattles) =>
        rule != RoomStartTestingRule.AnyTeam || fillIns == FillInTestingRule.Off || fillInBattles == FillInBattlesTestingRule.Melee
            ? null
            : "Room start, fill-ins of a room of one team: the empty team's have no owner and no client reports a hit on them " +
              ", so they stand and the battle ends by its time limit, whatever 'ten hits' the Room start line names; " +
              "a hit between a player and a fill-in of a team with a player " +
              (fillInCombat == FillInCombatTestingRule.On
                  ? fillInHit == FillInHitTestingRule.Formula
                      ? "takes the damage formula against the world weapon's row (fillInHit formula)"
                      : "takes a tenth of the fill-in's Life maximum (fillInHit off)"
                  : "is not applied (fillInCombat off)") +
              ".";
}
