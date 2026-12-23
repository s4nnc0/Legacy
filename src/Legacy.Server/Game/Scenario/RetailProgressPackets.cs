using System.Buffers.Binary;
using Legacy.Server.Diagnostics;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game.Scenario;

public static class RetailProgressPackets
{
    public const int HonorOffset = 12 + 0x04;

    public const int PaydayOffset = 12 + 0x16;

    public const int FameOffset = 12 + 0x18;

    public const int OfficerOffset = 12 + 0x1E;

    public const int TitleOffset = 12 + 0x20;

    public const int DomesticOffset = 12 + 0x28;

    public const int BonusOffset = 12 + 0x2D;

    /// <summary>03:01 wire 44, the title after the Status of wire 43.</summary>
    public const int RoomStateTitleOffset = CharacterStatus.RoomStateOffset + 1;

    private static readonly string[] StatusNames =
    [
        "Recruit", "Corporal", "Sergeant", "Lt. Major", "Guard", "Lt. Colonel", "Colonel", "Field General", "Support General",
        "Rear General", "Counselor General", "Front General", "4th Elite General", "Perimeter General", "Strategist General",
        "Chariot General", "Cavalry General", "Grand General", "Governor", "Governor General", "Grand Marshal",
    ];

    public static string StatusName(byte status) => status < StatusNames.Length ? StatusNames[status] : $"Status {status}";

    public static char FameRank(ushort fame) => fame switch
    {
        < 1000 => 'F',
        < 3000 => 'E',
        < 6000 => 'D',
        < 10_000 => 'C',
        < 15_000 => 'B',
        < 20_000 => 'A',
        _ => 'S',
    };

    /// <summary>The 03:12 reply with <paramref name="shown"/>'s values in the record.</summary>
    public static byte[] BuildCharacterRecord(int sequence, ProgressSnapshot shown)
    {
        ArgumentNullException.ThrowIfNull(shown);
        var reply = CharacterInfoRecord.Build(sequence, shown.Gold);
        BinaryPrimitives.WriteUInt32BigEndian(reply.AsSpan(HonorOffset), shown.Honor);
        BinaryPrimitives.WriteUInt16BigEndian(reply.AsSpan(PaydayOffset), shown.Payday);
        BinaryPrimitives.WriteUInt16BigEndian(reply.AsSpan(FameOffset), shown.Fame);
        reply[OfficerOffset] = shown.Officer;
        reply[CharacterStatus.CharacterRecordOffset] = shown.Status;
        reply[TitleOffset] = shown.StatusTitle;
        reply[OreSupply.CharacterInfoOffset] = shown.Ore;
        for (var index = 0; index < ProgressSnapshot.DomesticSkills; index++)
        {
            reply[DomesticOffset + index] = index < shown.DomesticLevels.Count ? shown.DomesticLevels[index] : (byte)0;
            reply[BonusOffset + index] = index < shown.DomesticBonuses.Count ? unchecked((byte)shown.DomesticBonuses[index]) : (byte)0;
        }
        return reply;
    }

    public static byte[] CharacterRecord(GameSessionContext session, int sequence, IGameRepository repository)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(repository);
        var shown = ProgressSnapshot.ReadWithEconomy(repository, session.AccountId, session.CharacterId);
        shown = shown with
        {
            DomesticBonuses = OfficerBonus.WithDomestic(shown.DomesticBonuses,
                OfficerBonus.OfficerFor(shown, repository, session.AccountId, session.CharacterId)),
        };
        ConsoleLog.Info($"Game[{session.ConnectionId}] Character Info (retail): Status {shown.Status} ({StatusName(shown.Status)}), " +
            $"title {shown.StatusTitle}, Officer {shown.Officer}, Honor {shown.Honor}, Gold {shown.Gold}, Fame {shown.Fame} " +
            $"({FameRank(shown.Fame)}), Ore {shown.Ore}, Payday {shown.Payday}, domestic {string.Join("/", shown.DomesticLevels)} " +
            $"(bonus {string.Join("/", shown.DomesticBonuses)}).");
        return BuildCharacterRecord(sequence, shown);
    }

    public static GameProtocolResult Apply(GameSessionContext session, GameProtocolResult response, IGameRepository repository)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(response);
        ArgumentNullException.ThrowIfNull(repository);
        ProgressSnapshot? shown = null;
        GameOutboundFrame[]? frames = null;
        List<string>? lines = null;
        byte? officer = null;
        List<string>? headers = null;
        for (var f = 0; f < response.Frames.Count; f++)
        {
            var frame = response.Frames[f];
            byte[][]? packets = null;
            for (var p = 0; p < frame.Packets.Count; p++)
            {
                var packet = frame.Packets[p];
                var offset = OwnStatusOffset(packet);
                var written = packet;
                if (offset >= 0)
                {
                    shown ??= ProgressSnapshot.Read(repository, session.AccountId, session.CharacterId);
                    written = WithHonor(WithValues(packet, offset, shown), offset, shown);
                    // The own 03:0F's field 8 is the name that the scripts after the House introduction print for the Ruler: without an
                    // Officer the Ruler of the force, in every scene.
                    if (shown.Officer == 0 && BinaryPrimitives.ReadUInt16BigEndian(written) == (ushort)GameOpcode.EntityInfo &&
                        offset - 1 > CharacterStatus.IdentityNameOffset && written[offset - 1] == 0)
                    {
                        officer ??= OfficerBonus.OfficerFor(shown, repository, session.AccountId, session.CharacterId);
                        if (officer.Value != 0)
                        {
                            written = ReferenceEquals(written, packet) ? packet.ToArray() : written;
                            written[offset - 1] = officer.Value;
                        }
                    }
                    // The own 03:0F's field 16: 1 while the First Battle's House report waits, so that the House's start creates task 160;
                    // fields 17 and 18 0 (FirstBattleReport).
                    if (shown.FirstBattleReportPending)
                        written = FirstBattleReport.WithField16(written, 1);
                }
                var headerAt = OfficerBonus.HeaderOffset(written);
                if (headerAt >= 0)
                {
                    shown ??= ProgressSnapshot.Read(repository, session.AccountId, session.CharacterId);
                    officer ??= OfficerBonus.OfficerFor(shown, repository, session.AccountId, session.CharacterId);
                    var withHeader = OfficerBonus.WithHeader(written, headerAt, OfficerBonus.BattleHeader(officer.Value), out var unexpected);
                    (headers ??= []).Add($"{BinaryPrimitives.ReadUInt16BigEndian(packet):X4}" +
                        (packet.Length >= 12 && BinaryPrimitives.ReadUInt16BigEndian(packet) is (ushort)GameOpcode.SceneTaskData or
                            (ushort)GameOpcode.SceneTaskAction ? $" {BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(10))}" : "") +
                        $" at wire {headerAt}" + (unexpected ? " (other bytes there, left)" : ""));
                    written = withHeader;
                }
                if (ReferenceEquals(written, packet))
                    continue;
                packets ??= [.. frame.Packets];
                packets[p] = written;
                if (offset >= 0 && BinaryPrimitives.ReadUInt16BigEndian(packet) == (ushort)GameOpcode.RoomState)
                    (lines ??= []).Add($"Game[{session.ConnectionId}] Progression: 0x0301 Status {packet[offset]} -> {shown!.Status} " +
                        $"({StatusName(shown.Status)}) at wire {offset}, title {packet[offset + 1]} -> {shown.StatusTitle} at wire {offset + 1}.");
            }
            if (packets is null)
                continue;
            frames ??= [.. response.Frames];
            frames[f] = frame with { Packets = packets };
        }
        if (headers is not null)
            ConsoleLog.Info($"Game[{session.ConnectionId}] Progression: the battle bonus of {OfficerBonus.Describe(officer!.Value)} in " +
                $"{string.Join(", ", headers)}.");
        if (frames is null)
            return response;
        if (lines is not null)
            foreach (var line in lines)
                ConsoleLog.Info(line);
        return response with { Frames = frames };
    }

    public static int OwnStatusOffset(ReadOnlySpan<byte> packet)
    {
        var offset = CharacterStatus.OffsetOf(packet);
        if (offset < 0)
            return -1;
        var opcode = (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(packet);
        // 03:13 as well: it is another player's record, never the asker's own values.
        if (opcode is GameOpcode.CharacterPanel or (GameOpcode)PlayerStatus.Opcode)
            return -1;
        if (opcode == GameOpcode.SceneTaskData && BinaryPrimitives.ReadUInt16BigEndian(packet[10..]) is 105 or 456 or 108)
            return -1;
        return offset;
    }

    /// <summary>The wire offset of field 9, the Status, in a 03:0F of any body, or -1: a negative result, a packet too short.</summary>
    public static int IdentityStatusOffset(ReadOnlySpan<byte> packet)
    {
        if (packet.Length <= CharacterStatus.IdentityNameOffset ||
            BinaryPrimitives.ReadUInt16BigEndian(packet) != (ushort)GameOpcode.EntityInfo ||
            BinaryPrimitives.ReadInt32BigEndian(packet[6..]) < 0)
            return -1;
        var name = packet[CharacterStatus.IdentityNameOffset..];
        var length = name[..Math.Min(name.Length, CharacterStatus.IdentityNameBytes)].IndexOf((byte)0);
        var offset = CharacterStatus.IdentityNameOffset + (length < 0 ? CharacterStatus.IdentityNameBytes : length) +
            CharacterStatus.IdentityAfterName;
        return offset + 1 < packet.Length ? offset : -1;
    }

    /// <summary>
    /// The shown values of another player's body, read for its 03:0F (<see cref="ProgressSnapshot.Read(IGameRepository, int, int)"/>).
    /// </summary>
    public static ProgressSnapshot Peer(IGameRepository repository, int accountId, int characterId) =>
        ProgressSnapshot.Read(repository, accountId, characterId);

    public static GameProtocolResult WithIdentity(GameProtocolResult result, ProgressSnapshot shown)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(shown);
        GameOutboundFrame[]? frames = null;
        for (var f = 0; f < result.Frames.Count; f++)
        {
            var frame = result.Frames[f];
            byte[][]? packets = null;
            for (var p = 0; p < frame.Packets.Count; p++)
            {
                var packet = frame.Packets[p];
                var offset = IdentityStatusOffset(packet);
                if (offset < 0)
                    continue;
                var written = WithValues(packet, offset, shown);
                if (ReferenceEquals(written, packet))
                    continue;
                packets ??= [.. frame.Packets];
                packets[p] = written;
            }
            if (packets is null)
                continue;
            frames ??= [.. result.Frames];
            frames[f] = frame with { Packets = packets };
        }
        return frames is null ? result : result with { Frames = frames };
    }

    /// <summary>The own 03:0F field 4, a u32 big-endian ten bytes before field 9 (wire 18+L..21+L).</summary>
    public const int OwnHonorBeforeStatus = 10;

    private static byte[] WithHonor(byte[] packet, int offset, ProgressSnapshot shown)
    {
        var at = offset - OwnHonorBeforeStatus;
        if (BinaryPrimitives.ReadUInt16BigEndian(packet) != (ushort)GameOpcode.EntityInfo || at <= CharacterStatus.IdentityNameOffset ||
            at + 4 > packet.Length || BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(at)) == shown.Honor)
            return packet;
        var copy = packet.ToArray();
        BinaryPrimitives.WriteUInt32BigEndian(copy.AsSpan(at), shown.Honor);
        return copy;
    }

    private static byte[] WithValues(byte[] packet, int offset, ProgressSnapshot shown)
    {
        byte[]? copy = null;
        void Write(int at, byte value)
        {
            if (at < 0 || at >= packet.Length || packet[at] == value)
                return;
            copy ??= packet.ToArray();
            copy[at] = value;
        }

        Write(offset, shown.Status);
        switch ((GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(packet))
        {
            case GameOpcode.RoomState:
                Write(offset + 1, shown.StatusTitle);
                break;
            case GameOpcode.EntityInfo:
                if (shown.Officer != 0)
                    Write(offset - 1, shown.Officer);
                Write(offset + 1, shown.StatusTitle);
                break;
        }
        return copy ?? packet;
    }
}
