using Legacy.Server.Domain;

namespace Legacy.Server.Game.Scenario;

public static class QuestResults
{
    /// <summary>Wire row +49 of the blob (u16 K.O.s), then the bytes +51..+56.</summary>
    public const int RowOffset = FirstBattleResultsCodec.HeaderLength;

    /// <summary>
    /// 13:02 of the quest battle <paramref name="result"/> opened Results for, when its record waits; false for any other battle.
    /// </summary>
    public static bool TryBuildData(int requestId, Character character, TutorialAttemptResult result, out byte[] data)
    {
        data = [];
        if (!Battle.Scenario.QuestBattleEnd.TryPeek(character.Id, result.AttemptId, out var record))
            return false;
        data = BuildData(requestId, character, result, record);
        return true;
    }

    /// <summary>The 13:02 of <paramref name="record"/>.</summary>
    public static byte[] BuildData(int requestId, Character character, TutorialAttemptResult result, QuestBattleRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var packet = FirstBattleResultsCodec.BuildData(requestId, character, result);
        var blob = packet.AsSpan(12, FirstBattleResultsCodec.DataBlobLength);
        blob[0] = FirstBattleResultsCodec.QuestMode;
        blob[2] = FirstBattleResultsCodec.QuestSuccess;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(blob[(RowOffset + 49)..], record.Knockouts);
        blob[RowOffset + 51] = 0;
        blob[RowOffset + 52] = record.Withdrawals;
        blob[RowOffset + 53] = record.Occupied;
        blob[RowOffset + 54] = record.Upgrades;
        // The Honor the battle stored, with the support item's factor, at most 255.
        blob[RowOffset + 55] = Battle.RetailItemEffects.ResultsHonor(record.AwardedHonor);
        blob[RowOffset + 56] = 0;
        return packet;
    }
}
