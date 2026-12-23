using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game;

/// <summary>The pages of the Main Commands menu behind <see cref="MainCommandsTestingRule"/>.</summary>
public static class MainCommandPages
{
    public const ushort Situation = 0x1401, RankingList = 0x1402, ForceInfo = 0x1409, Orders = 0x140E, GoodGovernance = 0x140F;

    /// <summary>The lists of 14 01, 0..40.</summary>
    public const int Lists = 41;

    /// <summary>The list with Melee victories, the third tab of the first page.</summary>
    public const int BattleResults = 2;

    public const int SituationLength = 12 + Lists * 12;

    public const int ForceBlock = 250, CityBlock = 240, LastBlock = 34;

    public const int ForceInfoLength = 10 + 3 * 2 + ForceBlock + CityBlock + LastBlock;

    public const byte LastForce = 38;

    private const uint NotRanked = 0xFFFFFFFF;

    /// <summary>
    /// The 14 01 a connection opened: the character it was for and the list of its Force in the same picture (null: none).
    /// </summary>
    private sealed record Opened(int AccountId, int CharacterId, byte[]? List);

    /// <summary>The ready 14 09 of a world, or why it has none.</summary>
    private sealed record WorldPage(CampaignWorld World, byte[]? Packet, string Problem);

    private static readonly ConditionalWeakTable<GameSessionContext, Opened> Windows = new();

    private static volatile MainCommandsTestingRule _rule = MainCommandsTestingRule.Off;
    private static volatile WorldPage? _world;

    public static MainCommandsTestingRule Rule => _rule;

    /// <summary>The test of the hooks: false under off.</summary>
    public static bool On => _rule != MainCommandsTestingRule.Off;

    public static void Use(MainCommandsTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.mainCommands must be off or retail; the configuration gives {rule:D}.");
        _rule = rule;
        MainCommandRankings.Clear();
    }

    /// <summary>The start line of testing.mainCommands.</summary>
    public static string StartLine() => $"Main Commands: {_rule} (" + (On
        ? "14 01 / 14 02 Situation: list 2 Battle Results from the Melee victories of the same Force, at most " +
          $"{MainCommandRankings.Rows}, read at most every {MainCommandRankings.Lifetime.TotalSeconds:0} s, the other lists empty; 14 09 Force Info: " +
          (PageOf(CampaignEntry.World) is { Packet: null } page
              ? $"not opened, {page.Problem}"
              : "the Campaign world's Forces and cities, population, domestic values and conflict points 0") +
          "; 14 0E no order and 14 0F no governance"
        : "Situation 14 01, Force Info 14 09, Orders 14 0E and Good Governance 14 0F answered with result 0, no window opens") + ").";

    /// <summary>The first read of the Battle Results picture, in the background; the start does not wait for it.</summary>
    public static void Warm(IGameRepository? repository)
    {
        if (On && repository is not null)
            MainCommandRankings.RefreshIfDue(repository);
    }

    /// <summary>
    /// The answer of one of the five requests in the client's own length; false for any other request, which goes on as under off.
    /// </summary>
    public static bool TryProcess(GameSessionContext session, ushort opcode, int sequence, ReadOnlySpan<byte> packet,
        IGameRepository repository, out GameProtocolResult result)
    {
        ArgumentNullException.ThrowIfNull(session);
        result = GameProtocolResult.None;
        if (opcode == RankingList)
        {
            if (packet.Length != 10)
                return false;
            result = GameProtocolResult.One(BuildListReply(session, sequence, BinaryPrimitives.ReadUInt32BigEndian(packet[6..])));
            return true;
        }
        if (packet.Length != 6)
            return false;
        switch (opcode)
        {
            case Situation:
                result = GameProtocolResult.One(OpenSituation(session, sequence, repository));
                return true;
            case ForceInfo when PageOf(CampaignEntry.World).Packet is { } ready:
                ConsoleLog.Info($"Game[{session.ConnectionId}] Main Commands: Force Info.");
                result = GameProtocolResult.One(WithSequence(ready, sequence));
                return true;
            case Orders or GoodGovernance:
                ConsoleLog.Info($"Game[{session.ConnectionId}] Main Commands: {(opcode == Orders ? "Orders, none" : "Good Governance, none")}.");
                result = GameProtocolResult.One(CityMainCommands.BuildResult(opcode, sequence, 1));
                return true;
            default:
                return false;
        }
    }

    /// <summary>14 01 from the picture held, with the character's own place in list 2.</summary>
    private static byte[] OpenSituation(GameSessionContext session, int sequence, IGameRepository repository)
    {
        var picture = MainCommandRankings.Held;
        MainCommandRankings.RefreshIfDue(repository);
        MainCommandRankings.Camp? camp = null;
        try
        {
            if (repository.GetCharacter(session.AccountId, session.CharacterId) is { } character)
                camp = picture.Camps.GetValueOrDefault(CityForceRecords.CampOf(character.Force));
        }
        catch (Exception failure) when (failure is not OutOfMemoryException)
        {
            ConsoleLog.Warning($"Game[{session.ConnectionId}] Main Commands: Situation without the character's Force ({failure.GetType().Name}); not ranked.");
        }
        Windows.AddOrUpdate(session, new Opened(session.AccountId, session.CharacterId, camp?.List));
        MainCommandRankings.Standing? standing = camp is not null && camp.Places.TryGetValue(session.CharacterId, out var held) ? held : null;
        ConsoleLog.Info($"Game[{session.ConnectionId}] Main Commands: Situation, Battle Results " +
            (standing is { } own ? $"place {own.Place + 1} with {own.Victories} victories" : "not ranked") + $", {camp?.Places.Count ?? 0} character(s) of the Force.");
        return BuildSituation(sequence, standing);
    }

    /// <summary>S2C 14 01: every list "not ranked" but list 2 of a character with a victory.</summary>
    internal static byte[] BuildSituation(int sequence, MainCommandRankings.Standing? standing)
    {
        var packet = new byte[SituationLength];
        BinaryPrimitives.WriteUInt16BigEndian(packet, Situation);
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(2), sequence);
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(6), 1);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(10), Lists * 12);
        for (var list = 0; list < Lists; list++)
            BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(12 + list * 12), NotRanked);
        if (standing is { } own)
        {
            BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(12 + BattleResults * 12), own.Place);
            BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(12 + BattleResults * 12 + 4), own.Victories);
        }
        return packet;
    }

    /// <summary>S2C 14 02 of the window this character opened on this connection; empty for any other list or without a window.</summary>
    private static byte[] BuildListReply(GameSessionContext session, int sequence, uint list) =>
        list == BattleResults && Windows.TryGetValue(session, out var opened) && opened.AccountId == session.AccountId &&
        opened.CharacterId == session.CharacterId && opened.List is { } ready
            ? WithSequence(ready, sequence)
            : CityMainCommands.BuildResult(RankingList, sequence, 1);

    private static byte[] WithSequence(byte[] ready, int sequence)
    {
        var packet = (byte[])ready.Clone();
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(2), sequence);
        return packet;
    }

    /// <summary>The ready 14 09 of a world, made once for each world the Campaign entry has.</summary>
    private static WorldPage PageOf(CampaignWorld world)
    {
        if (_world is { } held && ReferenceEquals(held.World, world))
            return held;
        var packet = BuildForceInfo(world, out var problem);
        var page = new WorldPage(world, packet, problem);
        _world = page;
        return page;
    }

    /// <summary>
    /// S2C 14 09 with the sequence 0, or null with the reason: a wrong length or a Force past the client's tables is never sent.
    /// </summary>
    internal static byte[]? BuildForceInfo(CampaignWorld world, out string problem)
    {
        ArgumentNullException.ThrowIfNull(world);
        problem = "";
        for (var city = 0; city < world.Cities.Count; city++)
            if (world.Cities[city].Owner > LastForce)
                problem = $"city {city} has the owner {world.Cities[city].Owner}, past the client's Force {LastForce}";
        foreach (var force in world.Forces)
            if (force.Force > LastForce)
                problem = $"a Force record names the Force {force.Force}, past the client's {LastForce}";
        var forces = CampaignEntryWireCodec.EncodeForces(world);
        var cities = CampaignEntryWireCodec.EncodeCities(world);
        if (forces.Length != ForceBlock || cities.Length != CampaignEntryWireCodec.CityBlobLength || cities.Length > CityBlock)
            problem = $"the records have {forces.Length} and {cities.Length} bytes";
        if (problem.Length != 0)
            return null;
        var packet = new byte[ForceInfoLength];
        BinaryPrimitives.WriteUInt16BigEndian(packet, ForceInfo);
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(6), 1);
        var at = 10;
        foreach (var (block, length) in new[] { (forces, ForceBlock), (cities, CityBlock), ([], LastBlock) })
        {
            BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(at), (ushort)length);
            block.CopyTo(packet, at + 2);
            at += 2 + length;
        }
        return packet;
    }
}
