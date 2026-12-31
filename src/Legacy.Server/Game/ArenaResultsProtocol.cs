using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Battle;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;
using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

/// <summary>Results after an Arena or Confront battle.</summary>
public static partial class ArenaResultsProtocol
{
    public const int RowLength = 69;
    public const int RowsPerSection = 4;

    /// <summary>The first row of the other team's panel.</summary>
    public const int OtherTeamRow = 12;
    public const byte ResultsMode = 5;

    private static readonly ConditionalWeakTable<GameSessionContext, ArenaBattleResult> Attached = new();

    public static bool TryAttach(GameSessionContext session)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (!ArenaBattleResults.TryTake(session.AccountId, session.CharacterId, out var result))
            return false;
        Attached.AddOrUpdate(session, result);
        ArenaResultsPresence.Join(session, result);
        return true;
    }

    public static bool TryGet(GameSessionContext session, out ArenaBattleResult result) => Attached.TryGetValue(session, out result!);

    public static void Detach(GameSessionContext session) => Attached.Remove(session);

    /// <summary>Header byte 0 that the Results state 7 turns into ARENA / COLOSSEUM.</summary>
    public const byte ArenaTitleMode = 16;

    /// <summary>Battlefields at or above this have no "BATTLE OF" title (0x13EB + byte 3 needs byte 3 below 0x29).</summary>
    public const byte TitledBattlefields = 0x29;

    /// <summary>The Results title.</summary>
    private static void ApplyTitle(byte[] blob, ArenaBattleResult result)
    {
        if (result.Mode == ArenaBattleCodec.ArenaMode)
            blob[0] = ArenaTitleMode;
        else if (result.Battlefield < TitledBattlefields)
            blob[3] = result.Battlefield;
    }

    public static byte[] BuildData(int requestId, ArenaBattleResult result, Func<int, int, Character?> characters)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(characters);
        var blob = new byte[FirstBattleResultsCodec.DataBlobLength];
        blob[0] = ResultsMode;
        blob[2] = result.IsVictory ? (byte)1 : result.IsDefeat ? (byte)3 : (byte)2;
        ApplyTitle(blob, result);
        ApplyMockResults(blob, result);
        var sections = new[] { result.Team, 1 - result.Team };
        for (var section = 0; section < sections.Length; section++)
        {
            var rows = SectionRows(result, sections[section]);
            for (var index = 0; index < rows.Length; index++)
            {
                var row = rows[index];
                var at = FirstBattleResultsCodec.HeaderLength + (section * OtherTeamRow + index) * RowLength;
                var name = blob.AsSpan(at, FirstBattleResultsCodec.NameLength);
                var written = 0;
                foreach (var rune in Login.CharacterNames.Wire(row.Name).EnumerateRunes())
                {
                    if (written + rune.Utf8SequenceLength >= name.Length) break;
                    written += rune.EncodeToUtf8(name[written..]);
                }
                BinaryPrimitives.WriteInt32BigEndian(blob.AsSpan(at + 39), row.CharacterId);
                BinaryPrimitives.WriteInt16BigEndian(blob.AsSpan(at + 43), SafeLook.Origin(characters(row.AccountId, row.CharacterId)?.Origin ?? 0));
                BinaryPrimitives.WriteUInt16BigEndian(blob.AsSpan(at + 49), (ushort)Math.Min(row.TotalKnockouts, ushort.MaxValue));
                blob[at + 51] = (byte)Math.Min(row.Knockouts, 255);
                blob[at + 52] = (byte)Math.Min(row.Withdrawals, 255);
                blob[at + 53] = (byte)Math.Min(row.Occupied, 255);
                blob[at + 54] = (byte)Math.Min(row.Upgrades, 255);
                blob[at + 55] = (byte)Math.Min(row.Honor, 255);
                // testing.battleRewards retail, battle mode 1: the rank suffix +56 (ArenaResultsProtocol.MeleeRank.cs).
                WriteMeleeRank(blob, at, result, row);
                // testing.resultsRank retail with testing.battleRewards off: the same rank suffix +56
                // (ArenaResultsProtocol.ResultsRank.cs).
                if (WritesResultsRank(result.Mode)) blob[at + RankOffset] = MeleeRankOf(result, row);
            }
        }
        WriteEquipmentAndPresence(blob, result);
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16((ushort)GameOpcode.BattleResultsData);
        writer.WriteInt32(requestId);
        writer.WriteInt32(0);
        writer.WriteUInt16(checked((ushort)FirstBattleResultsCodec.DataBlobLength));
        writer.WriteBytes(blob);
        return writer.ToArray();
    }
}
