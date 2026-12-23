using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle.Scenario;

/// <summary>
/// The player's Musou gauge of a quest battle (<see cref="PveMusou"/>, the same client code in mode 9 as the First Battle's).
/// </summary>
internal sealed partial class QuestMissionRuntime
{
    /// <summary>At most this many trace lines of the gauge's gains, and of its other moments, a battle.</summary>
    internal const int PveMusouGainLines = 20, PveMusouOtherLines = 40;

    private PveMusou? _pveMusou;
    private string _pveMusouTag = "Battle";
    private int _pveMusouGainTrace, _pveMusouOtherTrace;

    /// <summary>The battle's gauge; null without the client's tables (the latch).</summary>
    internal PveMusou? Musou => _pveMusou;

    /// <summary>The player's Life on the server's scale (0 while down).</summary>
    internal ushort PlayerLife => _life[TutorialStageCodec.PlayerRole];

    /// <summary>The battle's gauge, made at its bootstrap.</summary>
    internal void UsePveMusou(PveMusou? musou, long connectionId)
    {
        _pveMusou = musou;
        _pveMusouTag = $"Battle[{connectionId}]";
        if (musou is null)
            ConsoleLog.Warning($"{_pveMusouTag} quest {_battle.Task} Musou: no gauge (the client's weapon table is not loaded or the weapon's row has no Musou); " +
                "C2S 28 gets event 64 only after a recovery.");
        else
            ConsoleLog.Info($"{_pveMusouTag} quest {_battle.Task} Musou (retail): empty at the start, maximum {musou.Maximum}, set {musou.ActionSet}; " +
                $"a hit of the player gains by its move's power, a hit taken {PveMusou.TakenHitPower}'s, one event 38 an answer.");
    }

    /// <summary>The player's event 32 went with 02:08's answer.</summary>
    internal void BindPveMusou() => _pveMusou?.Bind();

    /// <summary>Whether the end began (the closing texts, the grade, 64:02): no event 38.</summary>
    private bool PveMusouClosed => Ending != QuestEnding.None || Terminal;

    /// <summary>
    /// After an accepted hit (<see cref="TryHit"/> true): the player's on an enemy, or an enemy's on the standing player.
    /// </summary>
    internal void PveMusouAfterHit(byte attacker, byte target, ClientHitDetail? hit)
    {
        if (_pveMusou is not { } musou || PveMusouClosed)
            return;
        if (attacker == TutorialStageCodec.PlayerRole)
        {
            if (musou.OnPlayerHit(hit) && (_pveMusouGainTrace++ < PveMusouGainLines || musou.Value == musou.Maximum))
                ConsoleLog.Info($"{_pveMusouTag} quest {_battle.Task} Musou gain: {musou.Describe()}.");
            return;
        }
        if (target == TutorialStageCodec.PlayerRole && _fellAt is null && musou.OnPlayerHitTaken(PlayerLife) &&
            (_pveMusouGainTrace++ < PveMusouGainLines || musou.Value == musou.Maximum))
            ConsoleLog.Info($"{_pveMusouTag} quest {_battle.Task} Musou gain (hit taken, Life {PlayerLife}): {musou.Describe()}.");
    }

    /// <summary>The player's action report: the mirror of the client's spending.</summary>
    internal void PveMusouObserveAction(ClientActionEvent action)
    {
        if (_pveMusou is not { } musou)
            return;
        var ended = musou.ObserveAction(action, out var started);
        if ((started || ended) && _pveMusouOtherTrace++ < PveMusouOtherLines)
            ConsoleLog.Info($"{_pveMusouTag} quest {_battle.Task} Musou {(started ? "started" : "spend ended")} (motion {action.Motion}): {musou.Describe()}.");
    }

    /// <summary>The end of a world event's answer, before the poll: at most one event 38.</summary>
    internal void PveMusouFlush(int sequence, List<byte[]> packets)
    {
        // The Remedy's step before the answer's one event 38 (QuestMissionRuntime.ItemEffects.cs).
        RetailItemsMusouStep();
        if (_pveMusou is { } musou && musou.Flush(sequence, PveMusouClosed, _fellAt is not null, packets) && musou.Value == musou.Maximum &&
            _pveMusouOtherTrace++ < PveMusouOtherLines)
            ConsoleLog.Info($"{_pveMusouTag} quest {_battle.Task} Musou full: {musou.Describe()}.");
    }

    /// <summary>C2S 28 with a gauge.</summary>
    private bool AnswerPveMusouRequest(PveMusou musou, int sequence, List<byte[]> packets)
    {
        if (!_begun || Terminal || _fellAt is not null || _life[TutorialStageCodec.PlayerRole] == 0)
            return false;
        packets.Add(TutorialRetailMusou.BuildApproval(sequence));
        var before = musou.Value;
        musou.Approve();
        MusouApprovals++;
        if (_pveMusouOtherTrace++ < PveMusouOtherLines)
            ConsoleLog.Info($"{_pveMusouTag} quest {_battle.Task} Musou request 28: approved (event 64) at {before}: {musou.Describe()}.");
        return true;
    }
}
