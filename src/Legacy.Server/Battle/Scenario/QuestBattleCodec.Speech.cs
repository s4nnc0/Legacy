using Legacy.Server.Game.Scenario;

namespace Legacy.Server.Battle.Scenario;

/// <summary>
/// Event 22 command 2 (a speech balloon) of a quest battle: the local text of the task's table and the speaking actor as its authored team
/// / index pair.
/// </summary>
internal static partial class QuestBattleCodec
{
    /// <summary>CAPF 741's object 2 (prototype 10, team 0): the ruler who speaks the lessons.</summary>
    internal const ushort RulerActor = 2;

    /// <summary>CAPF 741's object 259 (prototype 243, team 1): the commander, participant 1.</summary>
    internal const ushort CommanderActor = 259;

    internal const ushort CommanderLine = 29;

    internal static bool IsRulerLine(ushort text) => text is >= 1 and <= 8 or >= 10 and <= 15 or >= 17 and <= 21 or >= 23 and <= 27 or 30 or
        >= 36 and <= 39 or >= 41 and <= 49 or 59;

    internal static bool IsObjective(ushort text) => text is >= 50 and <= 54 or 79;

    /// <summary>Event 22 command 2.</summary>
    internal static byte[] BuildSpeech(int sequence, ushort text, ushort actor, QuestBattleTable.Row battle)
    {
        ArgumentNullException.ThrowIfNull(battle);
        if (text >= battle.TextCount)
            throw new ArgumentOutOfRangeException(nameof(text), $"Table {battle.TextTable} holds {battle.TextCount} texts.");
        if (actor > 0x2FF)
            throw new ArgumentOutOfRangeException(nameof(actor), "An authored actor is at most 0x2FF.");
        return Build22(sequence, 2, [text, (ushort)(actor >> 8), (ushort)(actor & 0xFF)]);
    }

    internal static byte[] BuildLesson(int sequence, ushort text, QuestBattleTable.Row battle) =>
        text == CommanderLine ? BuildSpeech(sequence, text, CommanderActor, battle)
        : IsRulerLine(text) ? BuildSpeech(sequence, text, RulerActor, battle)
        : BuildText(sequence, (ushort)(IsObjective(text) ? 65 : 0), text, battle);
}
