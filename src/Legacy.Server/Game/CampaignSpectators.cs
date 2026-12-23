using System.Buffers.Binary;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Persistence;
using Legacy.Server.World;

namespace Legacy.Server.Game;

/// <summary>
/// The Campaign selection of a character whose Force has no side in that Campaign (<see cref="CampaignSpectatorsTestingRule"/>).
/// </summary>
public static class CampaignSpectators
{
    /// <summary>Offset of side 0's four Force bytes in the council blob.</summary>
    public const int FirstSideForces = 80;

    /// <summary>Offset of side 1's four Force bytes.</summary>
    public const int SecondSideForces = FirstSideForces + 9;

    public const int ForcesPerSide = 4;

    public const int NoSide = 2;

    private const int SelectLength = 17; // 1701: the task envelope and u32 selection id

    private static CampaignSpectatorsTestingRule _rule = CampaignSpectatorsTestingRule.Admit;

    /// <summary>The rule the process runs with (testing.campaignSpectators, set once at start).</summary>
    public static CampaignSpectatorsTestingRule Rule => _rule;

    /// <summary>Sets the rule; a value outside the enum is refused and the rule stays.</summary>
    public static void Use(CampaignSpectatorsTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.campaignSpectators must be admit or refuse; the configuration gives {rule:D}.");
        _rule = rule;
    }

    /// <summary>The start line of the rule.</summary>
    public static string StartLine(CampaignSpectatorsTestingRule rule) =>
        $"Campaign spectators: {rule} (" + (rule == CampaignSpectatorsTestingRule.Refuse
            ? "a Campaign selection (1701) by a character whose camp is not among the Forces of that Campaign's War Council is " +
              "answered 0xFFFF1050: the client shows \"Canceling departure to battle due to one of the players being unable to " +
              "deploy.\", the task ends and the character stays in town; a character of either side enters the War Council unchanged"
            : "every Campaign of the list can be selected; a character of neither side enters the War Council, where the client " +
              "has no side for it") + ").";

    public static byte ServerTypeOf(byte force) =>
        CityForceRecords.CampOf(force) is > 0 and var camp ? camp : GameWireCodec.PlayerForce;

    public static int SideOf(ReadOnlySpan<byte> council, byte serverType)
    {
        if (council.Length < SecondSideForces + ForcesPerSide)
            throw new ArgumentOutOfRangeException(nameof(council));
        for (var side = 0; side < 2; side++)
        {
            var forces = council.Slice(side == 0 ? FirstSideForces : SecondSideForces, ForcesPerSide);
            foreach (var force in forces)
                if (force != 0 && force == serverType)
                    return side;
        }
        return NoSide;
    }

    public static bool TryRefuse(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (_rule != CampaignSpectatorsTestingRule.Refuse)
            return false;
        if (packet.Length != SelectLength || session.AccountId <= 0 || session.CharacterId <= 0 ||
            BinaryPrimitives.ReadUInt16BigEndian(packet) != CampaignEntryWireCodec.SelectRequest ||
            BinaryPrimitives.ReadUInt16BigEndian(packet[6..]) != CityNpcMenus.Campaign)
            return false;
        var selection = BinaryPrimitives.ReadUInt32BigEndian(packet[13..]);
        if (!CampaignEntry.World.TryFind(selection, out var campaign) || campaign.Council is null)
            return false;
        var force = repository.GetCharacter(session.AccountId, session.CharacterId)?.Force ?? 0;
        var serverType = ServerTypeOf(force);
        var council = CampaignCouncilWireCodec.EncodeCouncil(campaign, 1);
        if (SideOf(council, serverType) != NoSide)
            return false;
        CampaignEntry.Forget(session);
        result = GameProtocolResult.One(CampaignEntryWireCodec.BuildSelectionRefusal(BinaryPrimitives.ReadInt32BigEndian(packet[2..])));
        ConsoleLog.Info($"Game[{session.ConnectionId}] Campaign {campaign.Id} refused to a character of neither side (Force {force}, " +
            $"server type {serverType}; the War Council's Forces {Convert.ToHexString(council.AsSpan(FirstSideForces, ForcesPerSide))} and " +
            $"{Convert.ToHexString(council.AsSpan(SecondSideForces, ForcesPerSide))}): 0xFFFF1050, the task ends in town.");
        return true;
    }
}
