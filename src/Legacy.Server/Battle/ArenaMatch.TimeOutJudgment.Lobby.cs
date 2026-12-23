using Legacy.Server.Game;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    private ArenaOutcomeCode LobbyJudgedTimeOut()
    {
        var judgment = Rules.Judgment is { } announced ? LobbyJudgment.RoomJudgment(announced) : ArenaWireCodec.JudgmentCommanderKnockouts;
        var knockouts = TeamKnockouts();
        var code = Judged(judgment, _teamScore, knockouts);
        AuthorityLine($"time-out judgment (lobby): {MeleeObjectives.JudgmentName(judgment)}, commanders {_teamScore[0]} - {_teamScore[1]}, " +
            $"K.O.s {knockouts[0]} - {knockouts[1]}: 64:02 code {(byte)code}.");
        return code;
    }
}
