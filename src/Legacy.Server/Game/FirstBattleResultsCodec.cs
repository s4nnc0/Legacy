using System.Buffers.Binary;
using System.Text;
using Legacy.Server.Domain;
using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

public static class FirstBattleResultsCodec
{
    public const int DataBlobLength = 0x1405;
    public const int QueryLength = 0x24;
    public const int StatusBlobLength = 0x20;
    public const int HeaderLength = 15;
    // App 11 selects the same QUEST banner as the native mode-9 lobby from header byte 0.
    public const byte QuestMode = 9;
    public const byte QuestSuccess = 5;
    public const byte QuestFailure = 6;
    public const int NameLength = 31;
    public const int CharacterIdOffset = HeaderLength + 39;
    public const int OriginOffset = HeaderLength + 43;
    public const int KnockoutCountOffset = HeaderLength + 49;
    public const int SpecialFlagOffset = HeaderLength + 63;

    public static byte[] BuildData(
        int requestId, Character character, TutorialAttemptResult result)
    {
        ArgumentNullException.ThrowIfNull(character);
        ArgumentNullException.ThrowIfNull(result);
        if (result.AccountId != character.AccountId || result.CharacterId != character.Id)
            throw new ArgumentException("Results snapshot does not belong to this character.", nameof(result));
        var blob = new byte[DataBlobLength];
        blob[0] = QuestMode;
        blob[2] = result.Outcome switch
        {
            TutorialAttemptOutcome.Victory => QuestSuccess,
            TutorialAttemptOutcome.TimedOut => QuestFailure,
            _ => throw new ArgumentOutOfRangeException(nameof(result))
        };
        WriteUtf8(blob.AsSpan(HeaderLength, NameLength), Login.CharacterNames.Wire(character.Name));
        BinaryPrimitives.WriteInt32BigEndian(
            blob.AsSpan(CharacterIdOffset), character.Id);
        BinaryPrimitives.WriteInt16BigEndian(
            blob.AsSpan(OriginOffset), SafeLook.Origin(character.Origin));
        BinaryPrimitives.WriteUInt16BigEndian(
            blob.AsSpan(KnockoutCountOffset), result.KnockoutCount);
        // testing.progression retail: the row's Honor (+55) and place.
        if (Legacy.Server.Configuration.ProgressionRules.Retail) Scenario.FirstBattleHonor.WriteResultsRow(blob, HeaderLength, result);
        blob[SpecialFlagOffset] = 0;
        var writer = Begin(GameOpcode.BattleResultsData, requestId);
        writer.WriteInt32(0);
        writer.WriteUInt16(checked((ushort)DataBlobLength));
        writer.WriteBytes(blob);
        return writer.ToArray();
    }

    public static byte[] BuildStatus(int requestId)
    {
        var writer = Begin(GameOpcode.BattleResultsStatus, requestId);
        writer.WriteInt32(0);
        writer.WriteUInt16(StatusBlobLength);
        writer.WriteBytes(new byte[StatusBlobLength]);
        return writer.ToArray();
    }

    public static byte[] BuildExit(int requestId)
    {
        var writer = Begin(GameOpcode.BattleResultsExit, requestId);
        writer.WriteInt32(0);
        return writer.ToArray();
    }

    private static NetworkPacketWriter Begin(GameOpcode opcode, int requestId)
    {
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16((ushort)opcode);
        writer.WriteInt32(requestId);
        return writer;
    }

    private static void WriteUtf8(Span<byte> destination, string value)
    {
        var written = 0;
        foreach (var rune in value.EnumerateRunes())
        {
            if (written + rune.Utf8SequenceLength >= destination.Length) break;
            written += rune.EncodeToUtf8(destination[written..]);
        }
    }
}
