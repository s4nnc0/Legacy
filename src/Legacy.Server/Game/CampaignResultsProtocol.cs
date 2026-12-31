using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Battle;
using Legacy.Server.Domain;
using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

/// <summary>Results after a Campaign battle.</summary>
public static class CampaignResultsProtocol
{
    private static readonly ConditionalWeakTable<GameSessionContext, CampaignBattleResult> Attached = new();

    public const int RowByteOffset = FirstBattleResultsCodec.HeaderLength + 51;

    /// <summary>At the Game login of a Results return: takes the pending Campaign result of this character, if any.</summary>
    public static bool TryAttach(GameSessionContext session)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (!CampaignBattleResults.TryTake(session.AccountId, session.CharacterId, out var result))
            return false;
        Attached.AddOrUpdate(session, result);
        return true;
    }

    public static bool TryGet(GameSessionContext session, out CampaignBattleResult result) =>
        Attached.TryGetValue(session, out result!);

    public static void Detach(GameSessionContext session) => Attached.Remove(session);

    public static byte[] BuildData(int requestId, Character character, CampaignBattleResult result)
    {
        ArgumentNullException.ThrowIfNull(character);
        ArgumentNullException.ThrowIfNull(result);
        var blob = new byte[FirstBattleResultsCodec.DataBlobLength];
        blob[0] = CampaignBattleCodec.CampaignMode;
        blob[2] = result.IsVictory ? (byte)1 : result.IsDefeat ? (byte)3 : (byte)2;
        var name = blob.AsSpan(FirstBattleResultsCodec.HeaderLength, FirstBattleResultsCodec.NameLength);
        var written = 0;
        foreach (var rune in Login.CharacterNames.Wire(character.Name).EnumerateRunes())
        {
            if (written + rune.Utf8SequenceLength >= name.Length) break;
            written += rune.EncodeToUtf8(name[written..]);
        }
        BinaryPrimitives.WriteInt32BigEndian(blob.AsSpan(FirstBattleResultsCodec.CharacterIdOffset), character.Id);
        BinaryPrimitives.WriteInt16BigEndian(blob.AsSpan(FirstBattleResultsCodec.OriginOffset), SafeLook.Origin(character.Origin));
        BinaryPrimitives.WriteUInt16BigEndian(blob.AsSpan(FirstBattleResultsCodec.KnockoutCountOffset), result.KnockoutCount);
        blob[RowByteOffset + 0] = (byte)Math.Min(255, result.OfficersDefeated);
        blob[RowByteOffset + 1] = 0;
        blob[RowByteOffset + 2] = (byte)Math.Min(255, result.BasesCaptured);
        blob[RowByteOffset + 3] = (byte)Math.Min(255, result.FlaskUpgrades);
        blob[RowByteOffset + 4] = (byte)result.Honor;
        blob[RowByteOffset + 5] = 0;
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16((ushort)GameOpcode.BattleResultsData);
        writer.WriteInt32(requestId);
        writer.WriteInt32(0);
        writer.WriteUInt16(checked((ushort)FirstBattleResultsCodec.DataBlobLength));
        writer.WriteBytes(blob);
        return writer.ToArray();
    }
}
