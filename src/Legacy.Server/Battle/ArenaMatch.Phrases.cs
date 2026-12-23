using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

/// <summary>The voice phrases of <see cref="BattlePhraseTestingRule"/>.</summary>
public sealed partial class ArenaMatch
{
    private static BattlePhraseTestingRule _battlePhraseRule = BattlePhraseTestingRule.Off;

    /// <summary>The rule of every match started afterwards (set once at start).</summary>
    public static void UseBattlePhraseRule(BattlePhraseTestingRule rule) => _battlePhraseRule = rule;

    public static BattlePhraseTestingRule BattlePhraseRule => _battlePhraseRule;

    private readonly BattlePhraseTestingRule _battlePhrases = _battlePhraseRule;

    public const byte CapturePhrase = 32, SupplyCapturePhrase = 33, OfficerDefeatedPhrase = 34, VictoryPhrase = 35, DefeatPhrase = 36;

    private int _phraseTrace;

    /// <summary>Event 49 of <paramref name="speaker"/> to every populated seat.</summary>
    private void SayPhrase(int speaker, byte phrase, Dictionary<long, List<byte[]>> outbound)
    {
        foreach (var seat in PopulatedSeats(-1))
            Queue(outbound, seat.Participant, ArenaBattleCodec.Shout(new ArenaBattleCodec.Events(), phrase, (byte)speaker));
    }

    /// <summary>The player whose layout object took the base says its capture line; an NPC or a lieutenant says nothing.</summary>
    private void SayCapturePhrase(ArenaNpcField.BaseCapture capture, ushort capturer, Dictionary<long, List<byte[]>> outbound)
    {
        if (_battlePhrases != BattlePhraseTestingRule.Server ||
            Participants.FirstOrDefault(item => item.Spawn.ObjectId == capturer) is not { } player || _gone[player.Index])
            return;
        var supply = capture.Index < Rules.Bases.Count && Rules.Bases[capture.Index].IsSupply;
        SayPhrase(player.Index, supply ? SupplyCapturePhrase : CapturePhrase, outbound);
        if (_phraseTrace++ < 40)
            ConsoleLog.Info($"Arena match {Id}: p{player.Index} says its {(supply ? "supply base " : "")}capture phrase (event 49 id " +
                $"{(supply ? SupplyCapturePhrase : CapturePhrase)}) for base {capture.Index}.");
    }

    /// <summary>At the end: the winners' victory lines and the others' defeat lines (none in a draw), before the outcome packet.</summary>
    private void SayEndPhrases(ArenaOutcomeCode code, Dictionary<long, List<byte[]>> outbound)
    {
        if (_battlePhrases != BattlePhraseTestingRule.Server || code == ArenaOutcomeCode.Draw)
            return;
        foreach (var participant in Participants)
        {
            if (_gone[participant.Index] || _seats[participant.Index] is not { Populated: true })
                continue;
            SayPhrase(participant.Index, IsWin(code, participant.Team) ? VictoryPhrase : DefeatPhrase, outbound);
        }
        ConsoleLog.Info($"Arena match {Id}: the end phrases (event 49 ids {VictoryPhrase} / {DefeatPhrase}) for outcome {(byte)code}.");
    }
}
