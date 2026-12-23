using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Battle;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;
using Legacy.Server.World;

namespace Legacy.Server.Game;

/// <summary><see cref="HouseVisitTestingRule"/>: the visit of a friend's House from a plaza's Quarters door.</summary>
public static partial class HouseVisit
{
    /// <summary>C2S of task 87 House and of task 88 Visit.</summary>
    internal const ushort HouseRequest = 0x0A08, VisitRequest = 0x0A09;

    /// <summary>The rows of the Quarters door's menu, the tasks they start: 87 House, 88 Visit.</summary>
    internal const ushort HouseCommand = 87, VisitCommand = 88;

    /// <summary>The views of a friend's House: 142 the Armory's, 146 the Wardrobe's.</summary>
    internal const ushort ArmoryView = 142, WardrobeView = 146;

    /// <summary>The interaction mode of a furniture task (0A0B wire 8).</summary>
    internal const byte ViewMode = 3;

    /// <summary>The refusals of 0A08 / 0A09.</summary>
    internal const int Unable = unchecked((int)0xFFFF0FB6), NotAFriend = unchecked((int)0xFFFF0FBC), NotInTown = Friends.NotInTown;

    /// <summary>The House and the Garden of scene-routes.json.</summary>
    internal const string HouseId = "house", GardenId = GardenShedWireCodec.SceneId;

    /// <summary>The Armory's template (its rows hang on the weapon catalog, as in the own House).</summary>
    internal const ushort ArmoryTemplate = 5;

    private const int ObjectClass = unchecked((int)0xFF000000), FurnitureClass = 0x01000000, SlotMask = 0x00FFFFFF;

    internal static readonly IReadOnlyList<ushort> DoorRows = [HouseCommand, VisitCommand];
    internal static readonly IReadOnlyList<ushort> ArmoryRows = [ArmoryView];
    internal static readonly IReadOnlyList<ushort> WardrobeRows = [WardrobeView];

    /// <summary>
    /// A visit: the visitor, the friend whose House it is, the plaza and door it began at, and the friend's furniture then.
    /// </summary>
    private sealed record Visit(WorldSnapshot World, int Account, int Character, int OwnerAccount, int OwnerCharacter,
        DateTimeOffset OwnerCreatedAt, int PlazaKey, int Door, HouseFurnitureItem[] OwnerRows);

    private static readonly ConditionalWeakTable<GameSessionContext, Visit> Visits = new();

    private static volatile HouseVisitTestingRule _rule = HouseVisitTestingRule.Off;

    /// <summary>The configured rule (testing.houseVisit, set once at start in both roles).</summary>
    public static HouseVisitTestingRule Rule => _rule;

    /// <summary>The test of the hooks: retail with testing.friends retail and testing.progression off; false under off.</summary>
    public static bool On => _rule == HouseVisitTestingRule.Retail && Friends.On && !ProgressionRules.Retail;

    /// <summary>The lines of faults: ten per ten seconds, the rest counted.</summary>
    internal static readonly FaultLineBudget Lines = new(10, TimeSpan.FromSeconds(10));

    /// <summary>Sets the rule; a value outside the enum is refused and the rule stays.</summary>
    public static void Use(HouseVisitTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.houseVisit must be off or retail; the configuration gives {rule:D}.");
        _rule = rule;
    }

    private const string HeldLine = "House visit: Retail is held off (it needs testing.friends retail and testing.progression off); " +
        "the Quarters door, 0A08, 0A09, 142 and 146 stay unchanged.";

    /// <summary>The start line of testing.houseVisit.</summary>
    public static string StartLine() => _rule == HouseVisitTestingRule.Off
        ? "House visit: Off (the second click on a Quarters door gets its completion, 0A09 the friends answer, 0A08, 142 and 146 " +
          "unchanged)."
        : On
            ? "House visit: Retail (the Quarters door opens 87 House / 88 Visit; 0A09 to a friend in town enters the friend's House " +
              "with its furniture, whose Armory and Wardrobe show the friend's weapons and gear by 142 / 146 View; nothing of the " +
              "friend is written)."
            : HeldLine;

    /// <summary>
    /// The start, given the configured testing.friends and testing.progression: a warning for a configured retail that cannot run, else
    /// <see cref="StartLine"/>.
    /// </summary>
    public static void Announce(FriendsTestingRule friends, ProgressionTestingRule progression)
    {
        if (_rule == HouseVisitTestingRule.Retail && (friends == FriendsTestingRule.Off ||
                progression == ProgressionTestingRule.Retail || ProgressionRules.Retail))
            ConsoleLog.Warning(HeldLine);
        else
            ConsoleLog.Info(StartLine());
    }

    /// <summary>
    /// The Quarters door's 0A0E, 0A08, 0A09, and in a friend's House the furniture's 0A0E and 0A0B 142 / 146, ahead of the town handlers.
    /// </summary>
    public static bool TryProcess(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world, IGameRepository repository,
        ClientWeaponCatalog weapons, out GameProtocolResult result)
    {
        ArgumentNullException.ThrowIfNull(session);
        result = GameProtocolResult.None;
        SocialPresence.HookProbe?.Invoke("HouseVisit.TryProcess", session.ConnectionId);
        if (!On || packet.Length < 10 || session.AccountId <= 0 || session.CharacterId <= 0)
            return false;
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(weapons);
        var opcode = BinaryPrimitives.ReadUInt16BigEndian(packet);
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        switch (opcode)
        {
            case (ushort)GameOpcode.SceneObjectInteraction when packet.Length == 10:
                return TryClick(session, sequence, BinaryPrimitives.ReadInt32BigEndian(packet[6..]), world, weapons, out result);
            case HouseRequest when packet.Length == 10:
                result = OwnHouse(session, sequence, BinaryPrimitives.ReadInt32BigEndian(packet[6..]), world, repository);
                return true;
            case VisitRequest when packet.Length == 14:
                result = Enter(session, sequence, BinaryPrimitives.ReadInt32BigEndian(packet[6..]),
                    BinaryPrimitives.ReadInt32BigEndian(packet[10..]), world, repository);
                return true;
            case (ushort)GameOpcode.SceneTaskData when packet.Length == 13 &&
                    BinaryPrimitives.ReadUInt16BigEndian(packet[6..]) is ArmoryView or WardrobeView:
                result = View(session, sequence, BinaryPrimitives.ReadUInt16BigEndian(packet[6..]), packet[8],
                    BinaryPrimitives.ReadInt32BigEndian(packet[9..]), world, repository, weapons);
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// While a visit stands: the House's 680B of 03:01 and of every 0A10 that stages the House, 0B10 and the 0C1A of the House's key carry
    /// the friend's furniture.
    /// </summary>
    public static GameProtocolResult Apply(GameSessionContext session, ReadOnlySpan<byte> request, GameProtocolResult response,
        WorldSnapshot world, IGameRepository repository)
    {
        ArgumentNullException.ThrowIfNull(session);
        SocialPresence.HookProbe?.Invoke("HouseVisit.Apply", session.ConnectionId);
        if (request.Length < 2)
            return response;
        var opcode = (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(request);
        if (opcode == GameOpcode.Login)
        {
            Visits.Remove(session);
            return response;
        }
        if (!Visits.TryGetValue(session, out var visit))
            return response;
        if (!ReferenceEquals(visit.World, world) || visit.Account != session.AccountId || visit.Character != session.CharacterId ||
            !world.TryGetScene(HouseId, out var house))
        {
            Visits.Remove(session);
            return response;
        }
        var inside = Home(world, house, session.CurrentSceneKey);
        if (!inside && session.PendingSceneKey == 0)
        {
            Visits.Remove(session);
            Note($"house visit: Game[{session.ConnectionId}] left the House of character {visit.OwnerCharacter}.");
            return response;
        }
        if (!inside && !Home(world, house, session.PendingSceneKey))
            return response;
        try
        {
            switch (opcode)
            {
                case GameOpcode.RoomState:
                    return Replace(response, house, visit.OwnerRows);
                // Every 0A10 that stages the House: the Garden's way back, and the plaza's Quarters door while the visit is staged.
                case GameOpcode.SceneInteraction when session.PendingSceneKey == house.Key:
                    return Replace(response, house, visit.OwnerRows);
                case GameOpcode.SceneLoad when request.Length == 6 && session.CurrentSceneKey == house.Key &&
                        session.PendingSceneKey == 0 && Single(response, GameOpcode.SceneLoad):
                    return GameProtocolResult.One(FurnitureStorageWireCodec.BuildHouseSceneLoad(
                        BinaryPrimitives.ReadInt32BigEndian(request[2..]), house.SceneDataHeader, visit.OwnerRows));
                case GameOpcode.SceneData when request.Length == 10 &&
                        BinaryPrimitives.ReadInt32BigEndian(request[6..]) == house.Key && Single(response, GameOpcode.SceneData):
                    return GameProtocolResult.One(GameWireCodec.BuildSceneData(
                        BinaryPrimitives.ReadInt32BigEndian(request[2..]), house.Key, house, visit.OwnerRows));
                default:
                    return response;
            }
        }
        catch (Exception exception) when (exception is InvalidDataException or ArgumentException or InvalidOperationException)
        {
            Warn($"house visit: Game[{session.ConnectionId}] 0x{(ushort)opcode:X4} keeps its answer: the House of character " +
                $"{visit.OwnerCharacter} is not built ({exception.Message}).");
            return response;
        }
    }

    /// <summary>Whether the connection is in a friend's House or its Garden, or on its way there.</summary>
    public static bool Visiting(GameSessionContext session)
    {
        ArgumentNullException.ThrowIfNull(session);
        SocialPresence.HookProbe?.Invoke("HouseVisit.Visiting", session.ConnectionId);
        return Visits.TryGetValue(session, out var visit) && visit.Account == session.AccountId &&
            visit.Character == session.CharacterId && visit.World.TryGetScene(HouseId, out var house) &&
            (Home(visit.World, house, session.CurrentSceneKey) || Home(visit.World, house, session.PendingSceneKey));
    }

    /// <summary>The friend whose House the connection visits, 0 for none.</summary>
    internal static int OwnerOf(GameSessionContext session) =>
        Visiting(session) && Visits.TryGetValue(session, out var visit) ? visit.OwnerCharacter : 0;

    // ---- the requests

    /// <summary>0A0E: the Quarters door's menu in a plaza, the friend's furniture in a visit; false for anything else.</summary>
    private static bool TryClick(GameSessionContext session, int sequence, int target, WorldSnapshot world, ClientWeaponCatalog weapons,
        out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (!world.TryGetScene(session.CurrentSceneKey, out var scene))
            return false;
        if (scene.Kind == SceneKind.Generic)
        {
            if (!AtQuartersDoor(session, scene, target, world, out _, out _))
                return false;
            result = GameProtocolResult.One(ClickMenu.Build(sequence, DoorRows));
            Note($"house visit: Game[{session.ConnectionId}] Quarters door 0x{target:X8} menu (87 House, 88 Visit).");
            return true;
        }
        if (!Active(session, world, out var visit, out var house))
            return false;
        var inHouse = session.CurrentSceneKey == house.Key;
        var slot = target & SlotMask;
        var furniture = inHouse && (target & ObjectClass) == FurnitureClass && slot < byte.MaxValue;
        var storage = target == FurnitureStorageWireCodec.Target && (inHouse || scene.Id == GardenId);
        if (!furniture && !storage)
            return false;
        session.Wardrobe.Clear();
        session.Armory.Clear();
        session.FurnitureStorage.Clear();
        session.GardenShed.Clear();
        var item = furniture ? Placed(visit, slot) : null;
        var rows = item is null || session.PendingSceneKey != 0 ? null
            : item.TemplateId == ArmoryTemplate ? (weapons.IsEmpty ? null : ArmoryRows)
            : IsWardrobe(item.TemplateId) ? WardrobeRows
            : null;
        if (rows is not null)
        {
            session.ClickMenuOpen = true;
            result = GameProtocolResult.One(ClickMenu.Build(sequence, rows));
            Note($"house visit: Game[{session.ConnectionId}] {(rows[0] == ArmoryView ? "Armory" : "Wardrobe")} of character " +
                $"{visit.OwnerCharacter}: {rows[0]} View.");
            return true;
        }
        if (item is not null)
            Note($"house visit: Game[{session.ConnectionId}] clicked template {item.TemplateId} of character {visit.OwnerCharacter}: " +
                "no rows for a visitor.");
        result = GameProtocolResult.One(GameWireCodec.BuildSceneInteractionCompletion(sequence, target));
        return true;
    }

    /// <summary>0A08 (task 87): the own House by the door's menu.</summary>
    private static GameProtocolResult OwnHouse(GameSessionContext session, int sequence, int door, WorldSnapshot world,
        IGameRepository repository)
    {
        try
        {
            if (!world.TryGetScene(session.CurrentSceneKey, out var plaza) ||
                !AtQuartersDoor(session, plaza, door, world, out var house, out var spawn))
                return Refuse(session, HouseRequest, sequence, Unable, $"door 0x{door:X8} is no Quarters door of this plaza");
            var character = repository.GetCharacter(session.AccountId, session.CharacterId);
            if (character is null)
                return Refuse(session, HouseRequest, sequence, Unable, "the character is not read");
            byte[] transition;
            try
            {
                transition = GameWireCodec.BuildSceneTransition(house, GameProtocolProcessor.HouseFurnitureOf(character, house));
            }
            catch (Exception exception) when (exception is InvalidDataException or ArgumentException or InvalidOperationException)
            {
                return Fault(session, HouseRequest, sequence, $"the own House is not built ({exception.Message})");
            }
            var acknowledgement = GameWireCodec.BuildSceneInteractionCompletion(sequence, door);
            Stage(session, house, spawn);
            Visits.Remove(session);
            LeadBack(session, world, plaza);
            Note($"house visit: Game[{session.ConnectionId}] own House by the Quarters door menu.");
            return new GameProtocolResult([GameOutboundFrame.One(acknowledgement), GameOutboundFrame.One(transition)]);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return Fault(session, HouseRequest, sequence, exception.GetType().Name);
        }
    }

    /// <summary>0A09 (task 88): the checks in their order, the first that fails answers; then the friend's House.</summary>
    private static GameProtocolResult Enter(GameSessionContext session, int sequence, int door, int friendId, WorldSnapshot world,
        IGameRepository repository)
    {
        try
        {
            if (!world.TryGetScene(session.CurrentSceneKey, out var plaza) ||
                !AtQuartersDoor(session, plaza, door, world, out var house, out var spawn))
                return Refuse(session, VisitRequest, sequence, Unable, $"door 0x{door:X8} is no Quarters door of this plaza");
            if (!SocialId.TryCharacter(friendId, out var friend) || friend == session.CharacterId)
                return Refuse(session, VisitRequest, sequence, NotAFriend, $"id 0x{friendId:X8} names no friend");
            FriendEntry? entry;
            try
            {
                entry = FriendStore.Supports(repository)
                    ? FriendStore.Of(repository, new FriendKey(session.AccountId, session.CharacterId))
                        .FirstOrDefault(item => item.CharacterId == friend)
                    : null;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return Fault(session, VisitRequest, sequence, $"the friend list is not read ({exception.GetType().Name})");
            }
            if (entry is null)
                return Refuse(session, VisitRequest, sequence, NotAFriend, $"character {friend} is no friend");
            if (FriendPresence.Of([friend]).GetValueOrDefault(friend, FriendsWire.Absent) != FriendsWire.Town)
                return Refuse(session, VisitRequest, sequence, NotInTown, $"character {friend} is not in town");
            var owner = repository.GetCharacter(entry.AccountId, friend);
            if (owner is null)
                return Refuse(session, VisitRequest, sequence, Unable, $"character {friend} is not read");
            HouseFurnitureItem[] rows;
            byte[] transition;
            try
            {
                rows = [.. GameProtocolProcessor.HouseFurnitureOf(owner, house) ?? []];
                transition = GameWireCodec.BuildSceneTransition(house, rows);
            }
            catch (Exception exception) when (exception is InvalidDataException or ArgumentException or InvalidOperationException)
            {
                return Fault(session, VisitRequest, sequence, $"the House of character {friend} is not built ({exception.Message})");
            }
            // More pieces around one place than the visitor's client can list would end it (HouseFurnitureReach).
            if (!HouseFurnitureReach.Fits(rows))
                return Refuse(session, VisitRequest, sequence, Unable, $"the House of character {friend} has more pieces around one place than a client lists");
            var acknowledgement = GameWireCodec.BuildSceneInteractionCompletion(sequence, door);
            Stage(session, house, spawn);
            Visits.AddOrUpdate(session, new Visit(world, session.AccountId, session.CharacterId, entry.AccountId, friend,
                owner.CreatedAt, plaza.Key, door, rows));
            LeadBack(session, world, plaza);
            Note($"house visit: Game[{session.ConnectionId}] visits the House of character {friend} from {plaza.Id}: " +
                $"{rows.Length} rows, level {house.SceneDataHeader[0]}.");
            return new GameProtocolResult([GameOutboundFrame.One(acknowledgement), GameOutboundFrame.One(transition)]);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return Fault(session, VisitRequest, sequence, exception.GetType().Name);
        }
    }

    // ---- the pieces

    /// <summary>
    /// A plaza (Generic), nothing staged, no client script, and the route of <paramref name="door"/> leads to the House; the spawn is the
    /// one the door's 0A10 stages (the route's own, else the House's).
    /// </summary>
    private static bool AtQuartersDoor(GameSessionContext session, Scene scene, int door, WorldSnapshot world, out Scene house,
        out SceneSpawn spawn)
    {
        house = null!;
        spawn = null!;
        if (scene.Kind != SceneKind.Generic || session.PendingSceneKey != 0 || session.OutstandingClientScript is not null ||
            !world.TryGetRoute(scene.Id, door, out var route) || route.To != HouseId ||
            !world.TryGetScene(HouseId, out house) || house.Kind != SceneKind.House)
            return false;
        spawn = route.SpawnOverride ?? house.Spawn;
        return true;
    }

    private static void LeadBack(GameSessionContext session, WorldSnapshot world, Scene plaza)
    {
        if (CityPeachNymph.IsPeachGarden(plaza.Key))
            CityPeachGarden.Entered(session, world, plaza.Key);
        else
            CityHouseReturn.Entered(session, world, plaza.Key);
    }

    /// <summary>
    /// The visit of the connection, for this world and this character, while it is in the House or the Garden or on its way.
    /// </summary>
    private static bool Active(GameSessionContext session, WorldSnapshot world, out Visit visit, out Scene house)
    {
        house = null!;
        if (!Visits.TryGetValue(session, out visit!) || !ReferenceEquals(visit.World, world) || visit.Account != session.AccountId ||
            visit.Character != session.CharacterId || !world.TryGetScene(HouseId, out house))
            return false;
        return Home(world, house, session.CurrentSceneKey) || Home(world, house, session.PendingSceneKey);
    }

    private static bool Home(WorldSnapshot world, Scene house, int key) =>
        key != 0 && (key == house.Key || world.TryGetScene(key, out var scene) && scene.Id == GardenId);

    /// <summary>The friend's placed piece in <paramref name="slot"/>, null for an empty or stored slot.</summary>
    private static HouseFurnitureItem? Placed(Visit visit, int slot) =>
        visit.OwnerRows.FirstOrDefault(row => row.Slot == slot && row.Orientation != HouseFurnitureItem.StoredOrientation);

    /// <summary>A piece whose rows in the own House are the Wardrobe's 144 Equip (<see cref="ClickMenu.FurnitureRows"/>).</summary>
    internal static bool IsWardrobe(int templateId) =>
        ClickMenu.FurnitureRows(templateId) is { } rows && rows.Contains(WardrobeWireCodec.TaskId);

    /// <summary>The four lines of the processor's staging of a scene (StageScene).</summary>
    private static void Stage(GameSessionContext session, Scene house, SceneSpawn spawn)
    {
        session.Lieutenants.ClearFarewell();
        session.ClickMenuOpen = false;
        session.PendingSceneKey = house.Key;
        session.PendingSpawn = spawn;
    }

    private static GameProtocolResult Replace(GameProtocolResult response, Scene house, HouseFurnitureItem[] rows)
    {
        GameOutboundFrame[]? frames = null;
        for (var f = 0; f < response.Frames.Count; f++)
        {
            var frame = response.Frames[f];
            byte[][]? packets = null;
            for (var p = 0; p < frame.Packets.Count; p++)
            {
                var packet = frame.Packets[p];
                if (packet.Length < 6 || BinaryPrimitives.ReadUInt16BigEndian(packet) != (ushort)GameOpcode.SceneTransition ||
                    BinaryPrimitives.ReadInt32BigEndian(packet.AsSpan(2)) != house.Key)
                    continue;
                packets ??= [.. frame.Packets];
                packets[p] = GameWireCodec.BuildSceneTransition(house, rows);
            }
            if (packets is null)
                continue;
            frames ??= [.. response.Frames];
            frames[f] = frame with { Packets = packets };
        }
        return frames is null ? response : response with { Frames = frames };
    }

    /// <summary>One frame of one packet of <paramref name="opcode"/>, sent at once.</summary>
    private static bool Single(GameProtocolResult response, GameOpcode opcode) =>
        response.Frames.Count == 1 && response.Frames[0].Packets.Count == 1 && response.Frames[0].Delay == TimeSpan.Zero &&
        response.Frames[0].Packets[0] is { Length: >= 2 } packet && BinaryPrimitives.ReadUInt16BigEndian(packet) == (ushort)opcode;

    // ---- the answers that refuse, and the lines

    private static GameProtocolResult Refuse(GameSessionContext session, ushort opcode, int sequence, int code, string reason)
    {
        Note($"house visit: Game[{session.ConnectionId}] {opcode:X4} refused with 0x{code:X8} ({reason}).");
        return GameProtocolResult.One(FriendsWire.BuildResult(sequence, code));
    }

    private static GameProtocolResult Fault(GameSessionContext session, ushort opcode, int sequence, string reason)
    {
        Warn($"house visit: Game[{session.ConnectionId}] {opcode:X4} refused with 0x{Unable:X8} ({reason}).");
        return GameProtocolResult.One(FriendsWire.BuildResult(sequence, Unable));
    }

    private static void Note(string line) => ConsoleLog.Info(line);

    private static void Warn(string line)
    {
        if (Lines.Admit(line) is { } admitted)
            ConsoleLog.Warning(admitted);
    }
}
