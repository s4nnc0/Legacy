using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

/// <summary>Replies of the Campaign row.</summary>
public static class CampaignEntryWireCodec
{
    public const ushort BattleRequest = 0x0801;
    public const ushort ListRequest = 0x1202;
    public const ushort SelectRequest = 0x1701;
    public const ushort ConfirmRequest = 0x1702;

    /// <summary>1701 result 0xFFFF1050.</summary>
    public const int SelectionRefused = unchecked((int)0xFFFF1050);

    public const int CityBlobLength = CampaignWorld.CityCount * 5; // u8 owner, u32 value
    public const int ForceRecordLength = 5 * 4 + 5 * 5 + 5;
    public const int ForceBlobLength = CampaignWorld.ForceRecordCount * ForceRecordLength;
    public const int ListRowLength = 18;
    private const int DescriptorDwords = 21;

    public static byte[] BuildEntry(int sequence, CampaignWorld world)
    {
        ArgumentNullException.ThrowIfNull(world);
        var cities = EncodeCities(world);
        var forces = EncodeForces(world);
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(BattleRequest);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        writer.WriteByte(1);
        writer.WriteByte(0);
        writer.WriteByte(0);
        writer.WriteUInt32(0);
        writer.WriteByte(0);
        writer.WriteByte(0);
        for (var i = 0; i < DescriptorDwords; i++)
            writer.WriteUInt32(0);
        writer.WriteUInt16((ushort)cities.Length);
        writer.WriteBytes(cities);
        writer.WriteUInt16((ushort)forces.Length);
        writer.WriteBytes(forces);
        return writer.ToArray();
    }

    public static byte[] EncodeCities(CampaignWorld world)
    {
        var writer = new NetworkPacketWriter();
        foreach (var city in world.Cities)
        {
            writer.WriteByte(city.Owner);
            writer.WriteUInt32(city.Value);
        }
        return writer.ToArray();
    }

    public static byte[] EncodeForces(CampaignWorld world)
    {
        var writer = new NetworkPacketWriter();
        foreach (var force in world.Forces)
        {
            for (var i = 0; i < 5; i++)
                writer.WriteUInt32(0);
            for (var i = 0; i < 5; i++)
            {
                writer.WriteUInt32(0);
                writer.WriteByte(0);
            }
            writer.WriteByte(force.Force);
            writer.WriteByte(0);
            writer.WriteByte(force.FirstCity);
            writer.WriteByte(force.SecondCity);
            writer.WriteByte(0);
        }
        return writer.ToArray();
    }

    public static byte[] BuildList(int sequence, IReadOnlyList<CampaignEvent> campaigns, byte viewerForce)
    {
        ArgumentNullException.ThrowIfNull(campaigns);
        if (campaigns.Count > CampaignWorld.ListCapacity)
            throw new ArgumentOutOfRangeException(nameof(campaigns));
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(ListRequest);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        writer.WriteByte((byte)campaigns.Count);
        foreach (var campaign in campaigns)
        {
            var label = campaign.Involves(viewerForce) ? campaign.OpponentOf(viewerForce) : campaign.SecondForce;
            writer.WriteUInt32(campaign.Id);
            writer.WriteByte(0); // City (read only with flags bit 0x80)
            writer.WriteByte(0);
            writer.WriteByte(campaign.FirstForce);
            writer.WriteByte(label);
            writer.WriteByte(campaign.SecondForce);
            writer.WriteByte(0); // y1: 0 selects " Army"
            writer.WriteByte(0);
            writer.WriteByte(0);
            writer.WriteByte(0);
            writer.WriteByte(0);
            writer.WriteByte(campaign.Battlefield);
            writer.WriteByte(0);
            writer.WriteByte(0);
            writer.WriteByte(0);
        }
        return writer.ToArray();
    }

    public static byte[] BuildSelection(int sequence, int leaderCharacterId, uint campaignId)
    {
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(SelectRequest);
        writer.WriteInt32(sequence);
        writer.WriteInt32(1);
        writer.WriteInt32(leaderCharacterId);
        writer.WriteUInt32(campaignId);
        return writer.ToArray();
    }

    public static byte[] BuildSelectionRefusal(int sequence)
    {
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(SelectRequest);
        writer.WriteInt32(sequence);
        writer.WriteInt32(SelectionRefused);
        return writer.ToArray();
    }

    public static byte[] BuildConfirmation(int sequence)
    {
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(ConfirmRequest);
        writer.WriteInt32(sequence);
        writer.WriteInt32(1);
        return writer.ToArray();
    }
}
