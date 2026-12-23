namespace Legacy.Server.Battle;

internal sealed partial class TutorialMissionRuntime
{
    /// <summary>The clock's timestamp of the player's fall while it is down; null while it stands.</summary>
    private long? _retailFellAt;

    /// <summary>Whether event 7 for role 0 still goes with the poll of the fall's answer.</summary>
    private bool _retailFallPending;

    private int _retailFalls, _retailRecoveries;

    /// <summary>Whether the player is down (fallen, not yet back).</summary>
    internal bool RetailPlayerDown => _retailFellAt is not null;

    /// <summary>The player's falls and recoveries in this attempt.</summary>
    internal (int Falls, int Recoveries) RetailFallCounts => (_retailFalls, _retailRecoveries);

    /// <summary>The player's Life after a hit by an enemy under the retail waves: down to 0, not held at 1.</summary>
    private int RetailPlayerFloor => _retailWaves ? 0 : 1;

    /// <summary>A hit took the player's Life to 0: it is down until the recovery; event 7 goes with this answer's poll.</summary>
    private void RetailPlayerFalls()
    {
        _health[TutorialStageCodec.PlayerRole] = 0;
        _retailFellAt = _clock.GetTimestamp();
        _retailFallPending = true;
        _retailFalls++;
        // testing.progression retail: no period of the special item while down (TutorialMissionRuntime.ItemEffects.cs).
        if (Legacy.Server.Configuration.ProgressionRules.Retail) RetailItemsDown();
    }

    /// <summary>The poll's part of the fall: event 7 for role 0 in the fall's own answer.</summary>
    private void RetailFallPoll(int sequence, List<byte[]> packets)
    {
        if (_retailFallPending)
        {
            packets.Add(TutorialRetailFall.BuildPlayerFall(sequence));
            _retailFallPending = false;
        }
        if (_retailFellAt is not { } fell || _clock.GetElapsedTime(fell) < TutorialRetailFall.ReviveWait)
            return;
        packets.Add(TutorialRetailFall.BuildRevive(sequence, TutorialRetailFall.ReviveX, TutorialRetailFall.ReviveZ,
            TutorialRetailFall.ReviveHeading, TutorialRetailFall.ReviveMode));
        _health[TutorialStageCodec.PlayerRole] = TutorialStageCodec.InitialHealth;
        _retailFellAt = null;
        _retailRecoveries++;
        RetailMusouRefilled();
        // testing.progression retail: the model of the gauge is full too, with no event 38 (TutorialMissionRuntime.PveMusou.cs).
        if (Legacy.Server.Configuration.ProgressionRules.Retail) PveMusouWithdrawn();
        // testing.progression retail: the special item's periods again from the recovery (TutorialMissionRuntime.ItemEffects.cs).
        if (Legacy.Server.Configuration.ProgressionRules.Retail) RetailItemsUp();
        NoteClientOwnText();
        // The Instructor's #52 and #53 once an attempt, while it still runs.
        if (_retailRecoveries == 1 && !_progress.IsTerminal)
        {
            packets.Add(TutorialMissionPresentationCodec.BuildSpeech(sequence, TutorialRetailFall.RecoverLine, InstructorActor));
            packets.Add(TutorialMissionPresentationCodec.BuildSpeech(sequence, TutorialRetailFall.UpgradesLine, InstructorActor));
        }
    }

    /// <summary>
    /// A text the client puts on its own queue: one more text on the model of the queue, as a sent one (<see cref="NoteClientTexts"/>).
    /// </summary>
    private void NoteClientOwnText()
    {
        _clientTextStart ??= _clock.GetTimestamp();
        var taken = ClientTextWait;
        _clientTextFree = _clock.GetElapsedTime(_clientTextStart.Value) + taken + TutorialRetailGrade.ClientTextTime;
        if (_retailEnding is null)
            return;
        var hold = _clock.GetElapsedTime(_scheduleStarted) + taken + TutorialRetailGrade.ClosingHold;
        if (hold > _retailHoldUntil)
            _retailHoldUntil = hold;
    }

    /// <summary>The delay to the recovery while the player is down; null while it stands.</summary>
    private TimeSpan? RetailReviveDelay => _retailFellAt is { } fell ? MaxZero(TutorialRetailFall.ReviveWait - _clock.GetElapsedTime(fell)) : null;

    /// <summary>
    /// The next wake while the player is down: the sooner of the recovery and the cue or closing delay of before (the same rule as
    /// <see cref="NextCueDelay"/>'s own).
    /// </summary>
    private TimeSpan? RetailNextWithRevive
    {
        get
        {
            var cue = Legacy.Server.Configuration.ProgressionRules.Retail && _retailEnding is not null ? RetailNextDelay
                : !_begun || _progress.IsTerminal || _cues.Count == 0 ? null : MaxZero(_cues.Peek().Due - _clock.GetElapsedTime(_scheduleStarted));
            var revive = RetailReviveDelay;
            return cue is null ? revive : revive is null || cue <= revive ? cue : revive;
        }
    }
}
