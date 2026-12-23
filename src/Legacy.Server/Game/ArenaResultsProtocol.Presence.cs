using System.Buffers.Binary;
using Legacy.Server.Battle;
using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

/// <summary>The Results rows' "weapon / item" line and lit numbers.</summary>
public static partial class ArenaResultsProtocol
{
    public const int WeaponOffset = 64;
    public const int ItemOffset = 66;
    public const int LitFlagsOffset = 0x827;
    public const int LitSectionStride = 12;
    public const int SectionCount = 2;
    public const int StatusLength = 0x20;
    public const int PresencePushLength = 5;
    public const byte LitTable = 0;

    /// <summary>The rows of one team in the order of the Results panel (at most four).</summary>
    public static ArenaResultRow[] SectionRows(ArenaBattleResult result, int team) =>
        result.Rows.Where(row => row.Team == team)
            .OrderByDescending(row => row.Knockouts).ThenBy(row => row.Withdrawals).ThenByDescending(row => row.TotalKnockouts)
            .Take(RowsPerSection).ToArray();

    /// <summary>Where the recipient of <paramref name="result"/> sees the character's row: section 0 its own team, 1 the other.</summary>
    public static bool TrySlotOf(ArenaBattleResult result, int characterId, out byte section, out byte row)
    {
        ArgumentNullException.ThrowIfNull(result);
        var sections = new[] { result.Team, 1 - result.Team };
        for (var index = 0; index < sections.Length; index++)
        {
            var rows = SectionRows(result, sections[index]);
            for (var slot = 0; slot < rows.Length; slot++)
            {
                if (rows[slot].CharacterId != characterId) continue;
                section = (byte)index;
                row = (byte)slot;
                return true;
            }
        }
        section = row = 0;
        return false;
    }

    private static void WriteEquipmentAndPresence(byte[] blob, ArenaBattleResult result)
    {
        var sections = new[] { result.Team, 1 - result.Team };
        for (var section = 0; section < sections.Length; section++)
        {
            var rows = SectionRows(result, sections[section]);
            for (var index = 0; index < rows.Length; index++)
            {
                var at = FirstBattleResultsCodec.HeaderLength + (section * OtherTeamRow + index) * RowLength;
                BinaryPrimitives.WriteUInt16BigEndian(blob.AsSpan(at + WeaponOffset), rows[index].WeaponId);
                BinaryPrimitives.WriteUInt16BigEndian(blob.AsSpan(at + ItemOffset), rows[index].ItemId);
                blob[LitFlagsOffset + section * LitSectionStride + index] =
                    ArenaResultsPresence.IsLit(result.MatchId, rows[index].CharacterId) ? (byte)1 : (byte)0;
            }
        }
    }

    /// <summary>13:03 of Arena/Confront Results: the lit numbers as they are now, the second table 0.</summary>
    public static byte[] BuildStatus(int requestId, ArenaBattleResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var flags = new byte[StatusLength];
        var sections = new[] { result.Team, 1 - result.Team };
        for (var section = 0; section < sections.Length; section++)
        {
            var rows = SectionRows(result, sections[section]);
            for (var index = 0; index < rows.Length; index++)
                flags[section * LitSectionStride + index] = ArenaResultsPresence.IsLit(result.MatchId, rows[index].CharacterId) ? (byte)1 : (byte)0;
        }
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16((ushort)GameOpcode.BattleResultsStatus);
        writer.WriteInt32(requestId);
        writer.WriteInt32(0);
        writer.WriteUInt16(StatusLength);
        writer.WriteBytes(flags);
        return writer.ToArray();
    }

    /// <summary>78:02 [section, row, table 0]: the row's number turns grey.</summary>
    public static byte[] BuildPresencePush(byte section, byte row)
    {
        if (section >= SectionCount || row >= RowsPerSection)
            throw new ArgumentOutOfRangeException(nameof(row));
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16((ushort)GameOpcode.BattleResultsPresencePush);
        writer.WriteByte(section);
        writer.WriteByte(row);
        writer.WriteByte(LitTable);
        return writer.ToArray();
    }
}
