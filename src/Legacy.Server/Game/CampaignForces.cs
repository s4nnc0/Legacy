using Legacy.Server.Configuration;

namespace Legacy.Server.Game;

/// <summary>The Forces the War Council and a Campaign front's room carry to the client (<see cref="CampaignForcesTestingRule"/>).</summary>
public static class CampaignForces
{
    private static CampaignForcesTestingRule _rule = CampaignForcesTestingRule.World;

    /// <summary>The rule the process runs with (testing.campaignForces, set once at start).</summary>
    public static CampaignForcesTestingRule Rule => _rule;

    /// <summary>True under camp: the council's and the room's Forces go out as camps.</summary>
    public static bool Camps => _rule == CampaignForcesTestingRule.Camp;

    /// <summary>Sets the rule; a value outside the enum is refused and the rule stays.</summary>
    public static void Use(CampaignForcesTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.campaignForces must be world or camp; the configuration gives {rule:D}.");
        _rule = rule;
    }

    /// <summary>The start line of the rule.</summary>
    public static string StartLine(CampaignForcesTestingRule rule) =>
        $"Campaign Forces: {rule} (" + (rule == CampaignForcesTestingRule.Camp
            ? "1704 names the leading Force of each side as the client's camp, Wei 13 as 1, so a Wei character takes the Wei " +
              "side of a Campaign and may open a front; an 0803 with the camp of its side is read as that World Force; the " +
              "room's 080B carries its Forces and Force lists as camps; the room and the battle keep the World Forces; Wei in Ling Ling, " +
              "Shu in Ru Xu Kou and Wu in Chang Ban stay without a side, so it goes with testing.campaignSpectators refuse"
            : "1704 and the room's 080B carry the World Forces, so a Wei character (camp 1) has no side in a Campaign with " +
              "Force 13 and an 0803 with camp 1 is refused") + ").";

    /// <summary>A Force as the client's camp: 13 (Wei) as 1; 1, 2 and 3 as they are; any other byte (no camp) as it is.</summary>
    public static byte ForClient(byte force) => CityForceRecords.CampOf(force) is > 0 and var camp ? camp : force;

    /// <summary>
    /// A copy of a room configuration (the 183-byte response layout) with its two leading Forces (wire 7 and 8) and its Force lists (wire
    /// 99..106) as camps.
    /// </summary>
    public static byte[] ForClient(ReadOnlySpan<byte> configuration)
    {
        if (configuration.Length != CampaignRoomWireCodec.ConfigurationLength)
            throw new ArgumentOutOfRangeException(nameof(configuration));
        var copy = configuration.ToArray();
        copy[CampaignRoomWireCodec.OwnForceOffset] = ForClient(copy[CampaignRoomWireCodec.OwnForceOffset]);
        copy[CampaignRoomWireCodec.EnemyForceOffset] = ForClient(copy[CampaignRoomWireCodec.EnemyForceOffset]);
        for (var i = 0; i < 8; i++)
            copy[CampaignRoomWireCodec.ForceListOffset + i] = ForClient(copy[CampaignRoomWireCodec.ForceListOffset + i]);
        return copy;
    }

    /// <summary>
    /// The 0803 fields read back as World Forces: wire 7 equal to the camp of the side's World Force (and not that Force itself) is that
    /// World Force.
    /// </summary>
    public static CampaignRoomWireCodec.Request AsWorld(CampaignRoomWireCodec.Request request, byte own) =>
        request.OwnForce != own && request.OwnForce == ForClient(own) ? request with { OwnForce = own } : request;
}
