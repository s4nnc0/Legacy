using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

/// <summary>
/// The player's Musou gauge of the First Battle under <see cref="Configuration.ProgressionTestingRule.Retail"/> (<see cref="PveMusou"/>).
/// </summary>
internal sealed partial class TutorialMissionRuntime
{
    internal const ushort MusouLessonText = 101, MusouSuccessText = 102;

    /// <summary>At most this many trace lines of the gauge's gains, and of its other moments, an attempt.</summary>
    internal const int PveMusouGainLines = 20, PveMusouOtherLines = 40;

    private PveMusou? _pveMusou;
    private string _pveMusouTag = "Battle";
    private bool _musouLessonSent, _musouLessonMusou, _musouSuccessSent;
    private int _pveMusouGainTrace, _pveMusouOtherTrace;

    /// <summary>The attempt's gauge; null without the client's tables (the latch).</summary>
    internal PveMusou? PveMusou => _pveMusou;

    internal (bool Lesson, bool Success) MusouLesson => (_musouLessonSent, _musouSuccessSent);

    /// <summary>The attempt's gauge, made at its bootstrap.</summary>
    internal void UsePveMusou(PveMusou? musou, long connectionId)
    {
        _pveMusou = musou;
        _pveMusouTag = $"Battle[{connectionId}]";
        if (musou is null)
            ConsoleLog.Warning($"{_pveMusouTag} First Battle Musou: no gauge (the client's weapon table is not loaded or the weapon's row has no Musou); " +
                "C2S 28 gets event 64 only after a recovery.");
        else
            ConsoleLog.Info($"{_pveMusouTag} First Battle Musou (retail): empty at the start, maximum {musou.Maximum}, set {musou.ActionSet}; " +
                $"a hit of the player gains by its move's power, a hit taken {PveMusou.TakenHitPower}'s, one event 38 an answer.");
    }

    /// <summary>The player's event 32 went with 02:08's answer.</summary>
    internal void BindPveMusou() => _pveMusou?.Bind();

    /// <summary>Whether the end of the attempt began (the closing lines, the grade, 64:02).</summary>
    private bool PveMusouClosed => _retailEnding is not null || _progress.IsTerminal;

    /// <summary>
    /// After an accepted hit: the player's on an enemy gains; an enemy's on the standing player gains as
    /// <see cref="PveMusou.TakenHitPower"/>.
    /// </summary>
    internal void PveMusouAfterHit(byte attacker, byte target, ClientHitDetail? hit, ushort remaining, int sequence, List<byte[]> packets)
    {
        if (_pveMusou is not { } musou || PveMusouClosed)
            return;
        if (attacker == TutorialStageCodec.PlayerRole)
        {
            if (musou.Active)
            {
                PveMusouSuccess(sequence, packets);
                return;
            }
            if (musou.OnPlayerHit(hit) && (_pveMusouGainTrace++ < PveMusouGainLines || musou.Value == musou.Maximum))
                ConsoleLog.Info($"{_pveMusouTag} First Battle Musou gain: {musou.Describe()}.");
            return;
        }
        if (target == TutorialStageCodec.PlayerRole && _retailFellAt is null && musou.OnPlayerHitTaken(remaining) &&
            (_pveMusouGainTrace++ < PveMusouGainLines || musou.Value == musou.Maximum))
            ConsoleLog.Info($"{_pveMusouTag} First Battle Musou gain (hit taken, Life {remaining}): {musou.Describe()}.");
    }

    /// <summary>The player's action report: the mirror of the client's spending.</summary>
    internal void PveMusouObserveAction(ClientActionEvent action, int sequence, List<byte[]> packets)
    {
        if (_pveMusou is not { } musou)
            return;
        var ended = musou.ObserveAction(action, out var started);
        if (started && _musouLessonSent)
            _musouLessonMusou = true;
        if (started && _pveMusouOtherTrace++ < PveMusouOtherLines)
            ConsoleLog.Info($"{_pveMusouTag} First Battle Musou started (motion {action.Motion}): {musou.Describe()}.");
        if (!ended)
            return;
        if (_pveMusouOtherTrace++ < PveMusouOtherLines)
            ConsoleLog.Info($"{_pveMusouTag} First Battle Musou spend ended (motion {action.Motion}): {musou.Describe()}.");
        PveMusouSuccess(sequence, packets);
    }

    /// <summary>The end of a world event's answer, before the poll: at most one event 38.</summary>
    internal void PveMusouFlush(int sequence, List<byte[]> packets)
    {
        // The Remedy's step before the answer's one event 38 (TutorialMissionRuntime.ItemEffects.cs).
        RetailItemsMusouStep();
        if (_pveMusou is { } musou && musou.Flush(sequence, PveMusouClosed, RetailPlayerDown, packets) && musou.Value == musou.Maximum &&
            _pveMusouOtherTrace++ < PveMusouOtherLines)
            ConsoleLog.Info($"{_pveMusouTag} First Battle Musou full: {musou.Describe()}.");
    }

    private void PveMusouWithdrawn() => _pveMusou?.OnWithdrawn();

    /// <summary>
    /// Whether the grade and 64:02 go with this answer or went already: the closing lines and the pause after them are over (from then the
    /// session takes no world event).
    /// </summary>
    private bool PveMusouGraded => _retailEnding is not null && !RetailClosing;

    /// <summary>
    /// C2S 28 with a gauge: event 64 whenever the attempt runs and the player stands, also in the closing lines after the end began.
    /// </summary>
    private bool AnswerPveMusouRequest(PveMusou musou, int sequence, List<byte[]> responses)
    {
        if (!_begun || PveMusouGraded || _retailFellAt is not null || _health[TutorialStageCodec.PlayerRole] == 0)
            return false;
        responses.Add(TutorialRetailMusou.BuildApproval(sequence));
        var before = musou.Value;
        musou.Approve();
        _retailMusouApprovals++;
        if (_pveMusouOtherTrace++ < PveMusouOtherLines)
            ConsoleLog.Info($"{_pveMusouTag} First Battle Musou request 28: approved (event 64) at {before}: {musou.Describe()}.");
        return true;
    }

    private void PveMusouSuccess(int sequence, List<byte[]> packets)
    {
        if (_musouSuccessSent || !_musouLessonMusou || PveMusouClosed || !_retailWaves)
            return;
        _musouSuccessSent = true;
        var line = TutorialMissionPresentationCodec.BuildNotification(sequence, MusouSuccessText);
        packets.Add(line);
        NoteClientTexts([line]);
        ConsoleLog.Info($"{_pveMusouTag} First Battle Musou lesson: #{MusouSuccessText} after the Musou.");
    }
}
