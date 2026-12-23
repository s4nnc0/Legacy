using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

/// <summary>Replies of the War Council.</summary>
public static class CampaignCouncilWireCodec
{
    public const ushort DataRequest = 0x1704;
    public const ushort CancelRequest = 0x1703;
    public const ushort LeaveRequest = 0x1705;
    public const ushort RoomListRequest = 0x0808;
    public const ushort RoomCreateRequest = 0x0803;
    public const ushort RoomJoinRequest = 0x0805;
    public const ushort RankingRequest = 0x1403;
    public const ushort RankingListRequest = 0x1404;

    public const int CouncilBlobLength = 25 + 73 + CampaignCouncil.FrontCount * 43;
    public const int BattlefieldRecordCount = CampaignWorld.BattlefieldCount;
    public const int RankingListCount = 4;

    public const int BattleUnavailable = unchecked((int)0xFFFF1079);

    public static byte[] BuildData(int sequence, CampaignEvent campaign, uint participants)
    {
        ArgumentNullException.ThrowIfNull(campaign);
        var blob = EncodeCouncil(campaign, participants);
        var writer = Begin(DataRequest, sequence, 1);
        writer.WriteUInt16((ushort)blob.Length);
        writer.WriteBytes(blob);
        return writer.ToArray();
    }

    public static byte[] BuildEnded(int sequence)
    {
        var writer = Begin(DataRequest, sequence, 1);
        writer.WriteUInt16(CouncilBlobLength);
        writer.WriteBytes(new byte[CouncilBlobLength]);
        return writer.ToArray();
    }

    public static byte[] EncodeCouncil(CampaignEvent campaign, uint participants)
    {
        var council = campaign.Council ?? throw new ArgumentException("The Campaign has no council.", nameof(campaign));
        var writer = new NetworkPacketWriter();
        writer.WriteUInt32(participants);
        for (var i = 0; i < 5; i++) writer.WriteUInt32(0);
        writer.WriteByte(0);

        writer.WriteUInt32(campaign.Id);
        writer.WriteByte(2);
        writer.WriteByte(0);
        writer.WriteByte(0);
        writer.WriteByte(campaign.Battlefield);
        writer.WriteUInt16(0);
        writer.WriteUInt32(0);
        writer.WriteUInt32(0);
        writer.WriteByte(council.TacticalMap);
        writer.WriteByte(0);
        for (var i = 0; i < 25; i++) writer.WriteByte(0);
        foreach (var front in council.Fronts)
        {
            writer.WriteByte(front.Lane);
            writer.WriteByte(0);
        }
        // What the battles of this Campaign did to its fronts so far (CampaignFrontProgress).
        var (firstMorale, secondMorale) = CampaignFrontProgress.ApplyMorale(campaign.Id, council.FirstMorale, council.SecondMorale);
        WriteSide(writer, campaign.FirstForce, firstMorale);
        WriteSide(writer, campaign.SecondForce, secondMorale);
        for (var index = 0; index < council.Fronts.Count; index++)
        {
            var front = CampaignFrontProgress.Apply(campaign.Id, index, council.Fronts[index]);
            writer.WriteByte(front.Node);
            writer.WriteByte(0);
            writer.WriteByte(front.State);
            WriteFive(writer, front.FirstGenerals);
            WriteFive(writer, front.FirstTroops);
            WriteFive(writer, front.SecondGenerals);
            WriteFive(writer, front.SecondTroops);
        }
        var blob = writer.ToArray();
        if (blob.Length != CouncilBlobLength)
            throw new InvalidOperationException("A Council blob has another length.");
        return blob;
    }

    private static void WriteSide(NetworkPacketWriter writer, byte force, uint morale)
    {
        if (CampaignForces.Camps) writer.WriteByte(CampaignForces.ForClient(force)); else
        writer.WriteByte(force);
        writer.WriteByte(0);
        writer.WriteByte(0);
        writer.WriteByte(0);
        writer.WriteByte(0);
        writer.WriteUInt32(morale);
    }

    private static void WriteFive(NetworkPacketWriter writer, IReadOnlyList<ushort> values)
    {
        for (var i = 0; i < CampaignCouncil.GeneralsPerSide; i++)
            writer.WriteUInt16(i < values.Count ? values[i] : (ushort)0);
    }

    /// <summary>0808 without rooms: sequence and result 0.</summary>
    public static byte[] BuildEmptyRoomList(int sequence) => Begin(RoomListRequest, sequence, 0).ToArray();

    public static byte[] BuildRoomRefusal(ushort opcode, int sequence)
    {
        if (opcode is not (RoomCreateRequest or RoomJoinRequest))
            throw new ArgumentOutOfRangeException(nameof(opcode));
        return Begin(opcode, sequence, BattleUnavailable).ToArray();
    }

    public static byte[] BuildBattlefieldRanking(int sequence)
    {
        var writer = Begin(RankingRequest, sequence, 1);
        var length = BattlefieldRecordCount * 3 * 4;
        writer.WriteUInt16((ushort)length);
        writer.WriteBytes(new byte[length]);
        return writer.ToArray();
    }

    public static byte[] BuildRankingLists(int sequence)
    {
        var writer = Begin(RankingListRequest, sequence, 1);
        for (var i = 0; i < RankingListCount; i++)
            writer.WriteUInt16(0);
        return writer.ToArray();
    }

    public static byte[] BuildCancel(int sequence) => Begin(CancelRequest, sequence, 1).ToArray();

    public static byte[] BuildLeave(int sequence) => Begin(LeaveRequest, sequence, 0).ToArray();

    private static NetworkPacketWriter Begin(ushort opcode, int sequence, int result)
    {
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(opcode);
        writer.WriteInt32(sequence);
        writer.WriteInt32(result);
        return writer;
    }
}
