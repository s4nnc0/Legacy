using Legacy.Server.Battle;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Game;

/// <summary>
/// testing.timeOutJudgment lobby (<see cref="TimeOutJudgmentTestingRule.Lobby"/>): the Judgment the creator of a Mock or Melee room chose
/// decides the time limit.
/// </summary>
public static class LobbyJudgment
{
    /// <summary>Whether the rule is lobby (set once at start, in both roles).</summary>
    public static bool Active => ArenaMatch.TimeOutJudgmentRule == TimeOutJudgmentTestingRule.Lobby;

    /// <summary>The Judgment a creator's wire 116 stands for: 0 and 1 K.O.s, 3 None, every other byte Commander K.O.s (2).</summary>
    public static byte RoomJudgment(byte wire) => wire switch
    {
        MeleeObjectives.JudgmentKnockouts or MeleeObjectives.JudgmentOverall => MeleeObjectives.JudgmentKnockouts,
        MeleeObjectives.JudgmentNone => MeleeObjectives.JudgmentNone,
        _ => ArenaWireCodec.JudgmentCommanderKnockouts,
    };

    /// <summary>
    /// The room configuration's wire 116 from the creator's request, for a Mock (0) or Melee (1) room the builder left a Confront.
    /// </summary>
    public static void ApplyRoom(ReadOnlySpan<byte> request, byte[] configuration, byte mode)
    {
        if (!Active || mode is not (0 or 1) || MeleeObjectives.Keeps(mode, configuration[ArenaWireCodec.VictoryConditionOffset]))
            return;
        configuration[ArenaWireCodec.JudgmentOffset] = RoomJudgment(request[ArenaWireCodec.JudgmentOffset]);
    }

    /// <summary>
    /// A Quick Melee create request of a Confront with Judgment Commander K.O.s (the server builds it; nobody chooses one).
    /// </summary>
    public static byte[] QuickRequest(byte[] request)
    {
        if (request[ArenaWireCodec.VictoryConditionOffset] != PvpKind.Variant)
            return request;
        var copy = request.ToArray();
        copy[ArenaWireCodec.JudgmentOffset] = ArenaWireCodec.JudgmentCommanderKnockouts;
        return copy;
    }

    /// <summary>The battle's rules with the room's Judgment (bootstrap wire 39) for a Confront.</summary>
    public static ArenaRules LaunchRules(int roomId, byte[] roomConfiguration, ArenaRules rules)
    {
        ArgumentNullException.ThrowIfNull(roomConfiguration);
        ArgumentNullException.ThrowIfNull(rules);
        if (rules.Objective is not null || roomConfiguration.Length <= ArenaWireCodec.JudgmentOffset)
            return rules;
        var judgment = RoomJudgment(roomConfiguration[ArenaWireCodec.JudgmentOffset]);
        ConsoleLog.Info($"Lobby judgment: room 0x{roomId:X8} launches a Confront with Judgment {MeleeObjectives.JudgmentName(judgment)} " +
            $"(bootstrap wire 39 = {judgment}).");
        return judgment == ArenaWireCodec.JudgmentCommanderKnockouts ? rules : rules with { Judgment = judgment };
    }

    /// <summary>Whether the link takes a Confront's rules with only a Judgment (0, 2 or 3): only under lobby.</summary>
    public static bool AcceptsLink(byte? objective, byte? judgment) => Active && objective is null && judgment is 0 or 2 or 3;

    /// <summary>The start line of lobby; null for every other value (their lines are unchanged).</summary>
    public static string? StartLine(TimeOutJudgmentTestingRule rule) => rule != TimeOutJudgmentTestingRule.Lobby ? null :
        $"Time-out judgment: {rule} (at the time limit the Judgment of the room's creator decides alone: K.O.s the teams' K.O.s, " +
        "Commander K.O.s the commander scores, None a draw, Overall Rating taken as K.O.s; an equal count is a draw, 64:02 code 5; " +
        "a Quick Melee Confront and the Arena stay Commander K.O.s).";
}
