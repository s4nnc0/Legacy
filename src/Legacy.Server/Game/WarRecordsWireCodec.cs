using System.Buffers.Binary;
using System.Text;
using Legacy.Server.Domain;
using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

/// <summary>The body of a War Records answer.</summary>
public static class WarRecordsWireCodec
{
    /// <summary>Longest name the parser copies before it stops.</summary>
    public const int MaximumNameLength = 0x1F;

    private const int StatisticsLength = 0x25 + 0x78;

    private const int RosterLength = (7 * 2) + (20 * 9);

    public const int AppearanceLength = 0x11 + 0x0E;

    /// <summary>Largest blob the handler accepts.</summary>
    public const int MaximumBlobLength = 0x1E0;

    /// <summary>What the Battle Records page puts on screen.</summary>
    public readonly record struct BattleRecord(
        int PlayTimeMinutes,
        int Sorties,
        int SortieVictories,
        int SortieDefeats,
        ushort CampaignSorties,
        ushort CampaignVictories,
        ushort CampaignDefeats,
        byte UnificationVictories);

    /// <summary>Builds the answer, doll and all.</summary>
    public static byte[] Build(int requestId, Character character, BattleRecord record) =>
        Build(requestId, character, record, RecentBattles.Empty);

    /// <summary>The answer with the recent battles of War Records → Statistics ("Recent Accomplishments").</summary>
    public static byte[] Build(int requestId, Character character, BattleRecord record, RecentBattles recent)
    {
        ArgumentNullException.ThrowIfNull(character);
        ArgumentNullException.ThrowIfNull(recent);
        var blob = BuildBlob(character, record, recent);
        if (blob.Length > MaximumBlobLength)
            throw new InvalidOperationException("War Records blob is longer than the client accepts.");
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16((ushort)GameOpcode.WarRecordsData);
        writer.WriteInt32(requestId);
        writer.WriteInt32(0);
        writer.WriteUInt16((ushort)blob.Length);
        writer.WriteBytes(blob);
        return writer.ToArray();
    }

    private static byte[] BuildBlob(Character character, BattleRecord record, RecentBattles recent)
    {
        var name = Encoding.UTF8.GetBytes(Login.CharacterNames.Wire(character.Name));
        if (name.Length > MaximumNameLength)
            name = name[..MaximumNameLength];
        var appearance = GameWireCodec.BuildAppearancePayload(character);
        if (appearance.Length != AppearanceLength)
            throw new InvalidOperationException("The appearance block is not 0x1F bytes long.");
        var blob = new byte[
            1 + name.Length + 1 + 2 + 12 + 4 + 2 +
            StatisticsLength + RosterLength + AppearanceLength];
        var at = 0;

        // The flag byte the parser takes before the name.
        blob[at++] = 0;

        // The name, and the NUL the parser writes before it moves on.
        name.CopyTo(blob, at);
        at += name.Length + 1;

        at += WriteUInt16(blob, at, 0);

        at += WriteInt32(blob, at, 0);
        at += WriteInt32(blob, at, 0);
        at += WriteInt32(blob, at, 0);
        at += WriteUInt16(blob, at, 0);
        at += WriteUInt16(blob, at, 0);
        at += 2;

        at += WriteInt32(blob, at, record.PlayTimeMinutes);
        at += WriteInt32(blob, at, record.Sorties);
        at += WriteInt32(blob, at, record.SortieVictories);
        at += WriteInt32(blob, at, record.SortieDefeats);
        at += WriteInt32(blob, at, 0);
        at += WriteUInt16(blob, at, 0);
        at += WriteUInt16(blob, at, record.CampaignSorties);
        at += WriteUInt16(blob, at, record.CampaignVictories);
        at += WriteUInt16(blob, at, record.CampaignDefeats);
        at += WriteUInt16(blob, at, 0);
        at += WriteUInt16(blob, at, 0);
        blob[at++] = record.UnificationVictories;
        at += WriteInt32(blob, at, 0);
        at += 0x78;

        WriteRecentBattles(blob, at, recent);
        at += RosterLength;

        appearance.CopyTo(blob, at);
        at += AppearanceLength;

        return at == blob.Length
            ? blob
            : throw new InvalidOperationException("War Records blob was not filled exactly.");
    }

    /// <summary>The number of battle rows the Statistics page reads.</summary>
    public const int RecentBattleCapacity = 20;

    /// <summary>One battle of the Statistics page: its length in seconds and what the player did in it.</summary>
    public readonly record struct RecentBattleRow(bool Victory, int LengthSeconds, int Occupied, int Knockouts, int Upgrades,
        int CommandersDefeated, int Withdrawals);

    /// <summary>The rows of the Statistics page, newest first.</summary>
    public sealed record RecentBattles(IReadOnlyList<RecentBattleRow> Rows, int Decided)
    {
        public static RecentBattles Empty { get; } = new([], 0);
    }

    private static void WriteRecentBattles(byte[] blob, int at, RecentBattles recent)
    {
        var rows = Math.Min(recent.Rows.Count, RecentBattleCapacity);
        var decided = Math.Clamp(recent.Decided, 0, rows);
        byte[] counts = [(byte)rows, (byte)rows, (byte)rows, (byte)rows, (byte)rows, (byte)decided, (byte)rows];
        for (var index = 0; index < counts.Length; index++)
            blob[at + index * 2] = counts[index];
        var row = at + 14;
        for (var index = 0; index < RecentBattleCapacity; index++, row += 9)
        {
            if (index >= rows) continue;
            var battle = recent.Rows[index];
            blob[row] = battle.Victory ? (byte)1 : (byte)0;
            BinaryPrimitives.WriteUInt16BigEndian(blob.AsSpan(row + 1), (ushort)Math.Clamp(battle.LengthSeconds, 0, ushort.MaxValue));
            blob[row + 3] = (byte)Math.Clamp(battle.Occupied, 0, byte.MaxValue);
            BinaryPrimitives.WriteUInt16BigEndian(blob.AsSpan(row + 4), (ushort)Math.Clamp(battle.Knockouts, 0, ushort.MaxValue));
            blob[row + 6] = (byte)Math.Clamp(battle.Upgrades, 0, byte.MaxValue);
            blob[row + 7] = (byte)Math.Clamp(battle.CommandersDefeated, 0, byte.MaxValue);
            blob[row + 8] = (byte)Math.Clamp(battle.Withdrawals, 0, byte.MaxValue);
        }
    }

    private static int WriteInt32(byte[] blob, int at, int value)
    {
        BinaryPrimitives.WriteInt32BigEndian(blob.AsSpan(at), value);
        return 4;
    }

    private static int WriteUInt16(byte[] blob, int at, ushort value)
    {
        BinaryPrimitives.WriteUInt16BigEndian(blob.AsSpan(at), value);
        return 2;
    }
}
