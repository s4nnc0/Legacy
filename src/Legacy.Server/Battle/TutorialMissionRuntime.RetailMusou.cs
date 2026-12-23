namespace Legacy.Server.Battle;

/// <summary>
/// The player's Musou under the retail waves (<see cref="TutorialRetailMusou"/>): the model of the client's gauge is empty from the
/// bootstrap and full after every event 28; C2S 28 of the standing player with the gauge full gets event 64 in the same answer and the
/// gauge is spent (the client drains it itself while the Musou runs), any other is refused; every C2S 43 gets event 90 in the same answer.
/// </summary>
internal sealed partial class TutorialMissionRuntime
{
    /// <summary>Whether the client's Musou of the player is full: since the last recovery no Musou was approved.</summary>
    private bool _retailMusouFull;

    private int _retailMusouApprovals;

    /// <summary>Whether the model of the client's gauge is full.</summary>
    internal bool RetailMusouFull => _retailMusouFull;

    /// <summary>The Musou requests approved in this attempt.</summary>
    internal int RetailMusouApprovals => _retailMusouApprovals;

    private void RetailMusouRefilled() => _retailMusouFull = true;

    /// <summary>C2S 28 under the retail waves: event 64 when the player stands and the gauge is full, the gauge then spent.</summary>
    internal bool AnswerRetailMusouRequest(int sequence, List<byte[]> responses)
    {
        // testing.progression retail: with the attempt's gauge every C2S 28 of the standing player gets event 64
        // (TutorialMissionRuntime.PveMusou.cs).
        if (Legacy.Server.Configuration.ProgressionRules.Retail && _pveMusou is { } pveMusou) return AnswerPveMusouRequest(pveMusou, sequence, responses);
        if (!_retailWaves || !_retailMusouFull || _retailFellAt is not null || _health[TutorialStageCodec.PlayerRole] == 0)
            return false;
        responses.Add(TutorialRetailMusou.BuildApproval(sequence));
        _retailMusouFull = false;
        _retailMusouApprovals++;
        return true;
    }

    /// <summary>Every C2S 43 of the report under the retail waves: event 90 in the same answer.</summary>
    internal int AnswerRetailMusouFinishes(ReadOnlySpan<byte> payload, int sequence, List<byte[]> responses)
    {
        if (!_retailWaves)
            return 0;
        var finishes = TutorialRetailMusou.CountFinishes(payload);
        for (var finish = 0; finish < finishes; finish++)
            responses.Add(TutorialRetailMusou.BuildRelease(sequence));
        return finishes;
    }
}
