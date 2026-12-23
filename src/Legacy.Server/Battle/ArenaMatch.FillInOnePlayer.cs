using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    /// <summary>Under onePlayer, a Mock Battle or an Arena launched by more than one player: no fill-ins.</summary>
    private bool OnePlayerRefuses => _fillInBattles == FillInBattlesTestingRule.OnePlayer && Participants.Count != 1;

    /// <summary>Under onePlayer, a place of the team with no player, in a Mock Battle or an Arena one player launched alone.</summary>
    private bool OnePlayerDrives(int place) =>
        _fillInBattles == FillInBattlesTestingRule.OnePlayer && FillInBattlesCover && Participants.Count == 1 &&
        EmptySinceLaunch is { } empty && place % 2 == empty;

    /// <summary>The line of a Mock Battle or an Arena that onePlayer leaves without fill-ins.</summary>
    private FillInState? NoOnePlayerFillIns(string name)
    {
        AuthorityLine($"no fill-ins ({_fillInMode}, {name}, fillInBattles {_fillInBattles}): {Participants.Count} players launched " +
            "it; fillInBattles onePlayer fills only a battle one player launched alone (roomStart anyTeam).");
        return null;
    }

    /// <summary>The start line of testing.fillInBattles onePlayer, with what testing.fillIns and testing.roomStart leave of it.</summary>
    public static string FillInOnePlayerStartLine(FillInTestingRule fillIns, RoomStartTestingRule roomStart) =>
        "Fill-in battles: onePlayer (a Mock Battle or an Arena that one player launched alone gets fill-ins at every empty " +
        "place of both teams, as under alone, and the player owns the empty team's as well as its own team's: event 31 and " +
        "then 43, so its client thinks for them and reports the hits between them and the player; this replaces, for such a " +
        "battle, \"the empty team's have no owner\" of the Room start line; launched by two or more players, of one team or " +
        "of two, none; a Melee Confront unchanged" + Needs(fillIns, roomStart) + ")";
}
