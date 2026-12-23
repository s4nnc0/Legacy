using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Text;
using Legacy.Server.Diagnostics;
using Legacy.Server.Persistence;
using Legacy.Server.Protocol;
using Legacy.Server.World;

namespace Legacy.Server.Game;

/// <summary>Courtyard and general offices of the Wei, Shu and Wu cities.</summary>
public static class CityCourtyard
{
    public const ushort InstructorRole = 214;
    public const ushort AdministratorRole = 230;
    public const ushort ProctorRole = 236;
    public const ushort PreceptorRole = 237;

    public const int GeneralEntity = 0x01010501;
    public const int ChiefEntity = 0x01010502;

    // Table 24 name deltas of the legend entries and the per-general name runs.
    private const ushort InstructorName = 744, AdministratorName = 1057, ProctorName = 1060, PreceptorName = 1061;
    private const ushort GuardNameBase = 437, ChiefNameBase = 997;

    // Section 12: Instructor actor 70 wears model 87 and Administrator actor 68 model 141; the Chief actors 60..64 wear models 85, 92, 91,
    // 88 and 86.
    private const ushort InstructorModel = 87, AdministratorModel = 141, ProctorModel = 107, PreceptorModel = 95, GuardModel = 107;
    private static readonly ushort[] ChiefModels = [85, 92, 91, 88, 86];

    // Office stage 3000: exit door centre (209, 352).
    private const short OfficeExitX = 209, OfficeExitZ = 352;
    private const short OfficeArrivalX = 209, OfficeArrivalZ = 325;
    private const short GeneralX = 209, GeneralZ = 185;
    private const short ChiefX = 155, ChiefZ = 205;

    public sealed record General(ushort Actor, string Name, ushort NameDelta)
    {
        /// <summary>Section 12 model of the actor; also the section 8 catalog id the Info panel reads.</summary>
        public ushort Model => checked((ushort)(Actor + 1));
        public ushort GuardName => checked((ushort)(GuardNameBase + Actor - 1));
        public ushort ChiefName => checked((ushort)(ChiefNameBase + Actor - 1));
    }

    /// <summary>
    /// An office door: handle ordinal, centre and the direction pointing into the courtyard (an axis, or a diagonal for the doors on the Wu
    /// courtyard's corners).
    /// </summary>
    public sealed record Office(int Door, short X, short Z, sbyte NormalX, sbyte NormalZ, General? Owner);

    public sealed record City(string Name, int CourtyardKey, int OfficeKey, int HandlePrefix, short CentreX, short CentreZ,
        IReadOnlyList<Office> Offices, int FirstEntity)
    {
        public int Handle(int door) => HandlePrefix | door;
        public int OfficeExit => (HandlePrefix & unchecked((int)0xFF000000)) | 0x000A0000;
    }

    private static readonly General[] WeiGenerals =
    [
        new(43, "Cao Pi", 31), new(6, "Xu Zhu", 34), new(23, "Zhang Liao", 29), new(24, "Sima Yi", 32),
        new(29, "Xu Huang", 30), new(30, "Zhang He", 28), new(31, "Zhen Ji", 35), new(40, "Cao Ren", 27),
    ];

    private static readonly General[] ShuGenerals =
    [
        new(15, "Liu Bei", 47), new(1, "Zhao Yun", 44), new(11, "Zhuge Liang", 48), new(20, "Ma Chao", 46),
        new(21, "Huang Zhong", 45), new(27, "Jiang Wei", 49), new(34, "Wei Yan", 50), new(42, "Yue Ying", 389),
    ];

    private static readonly General[] WuGenerals =
    [
        new(17, "Sun Quan", 60), new(8, "Lu Xun", 66), new(14, "Sun Shang Xiang", 149), new(26, "Gan Ning", 64),
        new(41, "Zhou Tai", 72), new(45, "Ling Tong", 71),
    ];

    public static IReadOnlyList<City> Cities { get; } =
    [
        // Wei Courtyard, stage 5020: offices at x 642 (+x), z 692 (+z) and x 1358 (-x).
        new("Wei", 0x00030109, 0x0003010A, 0x01090000, 1000, 1116,
        [
            Door(3, 642, 1207, 1, 0, WeiGenerals[0]), Door(4, 642, 1108, 1, 0, WeiGenerals[1]),
            Door(5, 642, 1007, 1, 0, WeiGenerals[2]), Door(6, 642, 907, 1, 0, WeiGenerals[3]),
            Door(7, 642, 807, 1, 0, WeiGenerals[4]), Door(8, 741, 692, 0, 1, WeiGenerals[5]),
            Door(9, 844, 692, 0, 1, WeiGenerals[6]), Door(10, 944, 692, 0, 1, WeiGenerals[7]),
            Door(11, 1043, 692, 0, 1, null), Door(12, 1142, 692, 0, 1, null), Door(13, 1243, 692, 0, 1, null),
            Door(14, 1358, 793, -1, 0, null), Door(15, 1358, 893, -1, 0, null), Door(16, 1358, 993, -1, 0, null),
            Door(17, 1358, 1094, -1, 0, null), Door(18, 1358, 1192, -1, 0, null),
        ], 0x01010401),
        // Shu Courtyard, stage 5010: offices at x 645 (+x), z 543 (+z) and x 1111 (-x).
        new("Shu", 0x00030309, 0x0003030A, 0x03090000, 870, 1395,
        [
            Door(3, 645, 1258, 1, 0, ShuGenerals[0]), Door(4, 645, 1159, 1, 0, ShuGenerals[1]),
            Door(5, 645, 1059, 1, 0, ShuGenerals[2]), Door(6, 645, 959, 1, 0, ShuGenerals[3]),
            Door(7, 645, 859, 1, 0, ShuGenerals[4]), Door(8, 645, 756, 1, 0, ShuGenerals[5]),
            Door(9, 645, 657, 1, 0, ShuGenerals[6]), Door(10, 822, 543, 0, 1, ShuGenerals[7]),
            Door(11, 921, 543, 0, 1, null), Door(12, 1111, 643, -1, 0, null), Door(13, 1111, 745, -1, 0, null),
            Door(14, 1111, 844, -1, 0, null), Door(15, 1111, 943, -1, 0, null), Door(16, 1111, 1043, -1, 0, null),
            Door(17, 1111, 1144, -1, 0, null), Door(18, 1111, 1243, -1, 0, null),
        ], 0x01010301),
        // Wu Courtyard, stage 5000: records 0 Central, 1 East and 18 West Plaza; the offices 2..17 run from x 442 (+x) round two corners
        // (+x+z, -x+z) along z 480 (+z) to x 1158 (-x).
        new("Wu", 0x00030209, 0x0003020A, 0x02090000, 800, 640,
        [
            Door(2, 442, 907, 1, 0, WuGenerals[0]), Door(3, 442, 810, 1, 0, WuGenerals[1]),
            Door(4, 442, 710, 1, 0, WuGenerals[2]), Door(5, 459, 650, 1, 1, WuGenerals[3]),
            Door(6, 530, 580, 1, 1, WuGenerals[4]), Door(7, 602, 508, 1, 1, WuGenerals[5]),
            Door(8, 653, 480, 0, 1, null), Door(9, 739, 480, 0, 1, null), Door(10, 842, 480, 0, 1, null),
            Door(11, 929, 480, 0, 1, null), Door(12, 987, 497, -1, 1, null), Door(13, 1058, 568, -1, 1, null),
            Door(14, 1130, 640, -1, 1, null), Door(15, 1158, 692, -1, 0, null), Door(16, 1158, 792, -1, 0, null),
            Door(17, 1158, 893, -1, 0, null),
        ], 0x01010601),
    ];

    /// <summary>Shu Courtyard record 0 (label 240, West Plaza) that scene-routes.json leaves unrouted.</summary>
    public const int ShuWestExit = 0x03090000;
    public const string ShuWestPlaza = "shu-west-plaza";

    private sealed record Visit(WorldSnapshot World, int Account, int Character, City City, Office Office);

    private static readonly ConditionalWeakTable<GameSessionContext, Visit> Visits = new();

    public static bool TryGetCity(int sceneKey, out City city)
    {
        // testing.progression retail, scenario 10: the offices hold its generals (Game.Scenario.ScenarioTen.Cities).
        if (Legacy.Server.Game.Scenario.ScenarioTen.Active) return Legacy.Server.Game.Scenario.ScenarioTen.TryGetCity(sceneKey, out city); else
        city = Cities.FirstOrDefault(candidate => candidate.CourtyardKey == sceneKey || candidate.OfficeKey == sceneKey)!;
        return city is not null;
    }

    /// <summary>The four courtyard officials and the guards of the occupied offices.</summary>
    public static IReadOnlyList<CityNpc> CourtyardRoster(City city)
    {
        ArgumentNullException.ThrowIfNull(city);
        var entity = city.FirstEntity;
        var roster = new List<CityNpc>
        {
            Official(entity++, "Instructor", InstructorName, InstructorRole, InstructorModel, city, 0, 30),
            Official(entity++, "Preceptor", PreceptorName, PreceptorRole, PreceptorModel, city, -35, 0),
            Official(entity++, "Administrator", AdministratorName, AdministratorRole, AdministratorModel, city, 35, 0),
            Official(entity++, "Proctor", ProctorName, ProctorRole, ProctorModel, city, 0, -30),
        };
        entity = city.FirstEntity + 0x10;
        foreach (var office in city.Offices.Where(office => office.Owner is not null))
        {
            // Beside the door: 45 units into the courtyard and 35 along the wall, facing the courtyard.
            var (x, z) = FromDoor(office, 45, 35);
            roster.Add(new CityNpc(entity++, $"{office.Owner!.Name}'s Guard", office.Owner.GuardName, 0, GuardModel, x, z,
                CityNpcRoster.HeadingToward(x, z, x + office.NormalX * 100, z + office.NormalZ * 100), CityNpcClick.Silent));
        }
        return roster;
    }

    /// <summary>The general and his Chief of the office the session entered, or none for an empty office.</summary>
    public static IReadOnlyList<CityNpc> OfficeRoster(General? owner, int officeIndex)
    {
        if (owner is null) return [];
        return
        [
            new CityNpc(GeneralEntity, owner.Name, owner.NameDelta, 0, owner.Model, GeneralX, GeneralZ,
                CityNpcRoster.HeadingToward(GeneralX, GeneralZ, OfficeExitX, OfficeExitZ), CityNpcClick.Menu, 0, CityNpcMenus.OfficeGeneral),
            new CityNpc(ChiefEntity, $"{owner.Name}'s Chief", owner.ChiefName, 0, ChiefModels[officeIndex % ChiefModels.Length],
                ChiefX, ChiefZ, CityNpcRoster.HeadingToward(ChiefX, ChiefZ, OfficeArrivalX, OfficeArrivalZ), CityNpcClick.Silent),
        ];
    }

    /// <summary>The office roster of this session's current office scene, when it entered through a door.</summary>
    public static bool TryGetOfficeRoster(GameSessionContext session, int sceneKey, out IReadOnlyList<CityNpc> roster)
    {
        roster = [];
        if (!TryGetCity(sceneKey, out var city) || city.OfficeKey != sceneKey) return false;
        if (!Visits.TryGetValue(session, out var visit) || visit.City != city || visit.Account != session.AccountId ||
            visit.Character != session.CharacterId)
            return true;
        roster = OfficeRoster(visit.Office.Owner, city.Offices.ToList().IndexOf(visit.Office));
        return true;
    }

    public static bool TryGetOwner(GameSessionContext session, int sceneKey, out General owner)
    {
        owner = null!;
        if (!TryGetCity(sceneKey, out var city) || city.OfficeKey != sceneKey || !Visits.TryGetValue(session, out var visit) ||
            visit.City != city || visit.Account != session.AccountId || visit.Character != session.CharacterId ||
            visit.Office.Owner is null)
            return false;
        owner = visit.Office.Owner;
        return true;
    }

    public static SceneSpawn OfficeArrival() =>
        new(OfficeArrivalX, OfficeArrivalZ, CityNpcRoster.GroundSnapHeight,
            CityNpcRoster.HeadingToward(OfficeArrivalX, OfficeArrivalZ, GeneralX, GeneralZ));

    /// <summary>In front of an office door, 70 units into the courtyard and facing it.</summary>
    public static SceneSpawn DoorReturn(Office office)
    {
        var (x, z) = FromDoor(office, 70, 0);
        return new SceneSpawn(x, z, CityNpcRoster.GroundSnapHeight,
            CityNpcRoster.HeadingToward(x, z, x + office.NormalX * 100, z + office.NormalZ * 100));
    }

    private enum Step { GuildName, GuildForm, TrainingRoom }

    /// <summary>The follow-up request a window of this session's open menu is waiting to have answered.</summary>
    private sealed record Pending(WorldSnapshot World, int Account, int Character, int Scene, int Entity, Step Step);

    private static readonly ConditionalWeakTable<GameSessionContext, Pending> Steps = new();

    /// <summary>Requests of the courtyard and office menus that the task classes send themselves.</summary>
    public static bool TryProcess(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        out GameProtocolResult result, IGameRepository? repository = null)
    {
        result = GameProtocolResult.None;
        if (packet.Length < 6 || session.AccountId <= 0 || session.CharacterId <= 0 || session.PendingSceneKey != 0 ||
            !TryGetCity(session.CurrentSceneKey, out var city) ||
            !CityNpcMenus.TryGetOpen(session, out var menu) || !ReferenceEquals(menu.World, world) ||
            menu.Account != session.AccountId || menu.Character != session.CharacterId || menu.Scene != session.CurrentSceneKey)
            return false;
        var opcode = BinaryPrimitives.ReadUInt16BigEndian(packet);
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        if (session.CurrentSceneKey == city.CourtyardKey)
        {
            if (!CityNpcRoster.TryFind(session, city.CourtyardKey, menu.EntityId, out var official)) return false;
            return official.RoleCode switch
            {
                InstructorRole => TryInstructor(session, packet, world, menu, opcode, sequence, out result),
                AdministratorRole => TryAdministrator(session, packet, menu, opcode, sequence, out result),
                _ => false,
            };
        }
        if (menu.EntityId != GeneralEntity || !TryGetOwner(session, session.CurrentSceneKey, out var owner))
            return false;
        return TryGeneral(session, packet, world, city, owner, menu, opcode, sequence, repository, out result);
    }

    /// <summary>Officer of the day of the Musou Board: the city's generals in office order, one per UTC day.</summary>
    public static General OfficerOfTheDay(City city, DateOnly day)
    {
        ArgumentNullException.ThrowIfNull(city);
        var owners = city.Offices.Select(office => office.Owner).OfType<General>().ToArray();
        return owners[day.DayNumber % owners.Length];
    }

    private static bool TryInstructor(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        CityNpcMenus.OpenMenu menu, ushort opcode, int sequence, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        // 1901 and 1903: sequence, u16 task, u8 mode and u32 target.
        if (packet.Length != 13 || BinaryPrimitives.ReadUInt16BigEndian(packet[6..]) != CityNpcMenus.Training ||
            BinaryPrimitives.ReadInt32BigEndian(packet[9..]) != menu.EntityId || !menu.Rows.Contains(CityNpcMenus.Training))
            return false;
        if (opcode == CityNpcMenus.TrainingRequest)
        {
            Steps.AddOrUpdate(session, new Pending(world, session.AccountId, session.CharacterId, menu.Scene, menu.EntityId, Step.TrainingRoom));
            result = GameProtocolResult.One(CityCourtyardWireCodec.BuildTraining(sequence));
            ConsoleLog.Info($"Game[{session.ConnectionId}] Instructor: Training, no room is waiting for members.");
            return true;
        }
        if (opcode != CityCourtyardWireCodec.TrainingRoomRequest || !TakeStep(session, world, menu, Step.TrainingRoom))
            return false;
        result = GameProtocolResult.One(CityCourtyardWireCodec.BuildTrainingRoom(sequence));
        ConsoleLog.Info($"Game[{session.ConnectionId}] Instructor: Training room not created, no battlefield holds the Tutorial.");
        return true;
    }

    private static bool TryAdministrator(GameSessionContext session, ReadOnlySpan<byte> packet, CityNpcMenus.OpenMenu menu,
        ushort opcode, int sequence, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (opcode == (ushort)GameOpcode.SceneTaskData && packet.Length == 13 &&
            BinaryPrimitives.ReadUInt16BigEndian(packet[6..]) == CityNpcMenus.Introduce &&
            BinaryPrimitives.ReadInt32BigEndian(packet[9..]) == menu.EntityId && menu.Rows.Contains(CityNpcMenus.Introduce))
        {
            result = GameProtocolResult.One(CityCourtyardWireCodec.BuildIntroductions(sequence));
            ConsoleLog.Info($"Game[{session.ConnectionId}] Administrator: Introduce, no Grand Masters.");
            return true;
        }
        // The Join Guild window sends 27 bytes: sequence, u8 and five u32 search fields.
        if (opcode != CityCourtyardWireCodec.GuildSearchRequest || packet.Length != 27 || !menu.Rows.Contains(CityNpcMenus.JoinGuild))
            return false;
        result = GameProtocolResult.One(CityCourtyardWireCodec.BuildGuildSearch(sequence));
        ConsoleLog.Info($"Game[{session.ConnectionId}] Administrator: Join Guild, no guild is recruiting.");
        return true;
    }

    private static bool TryGeneral(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world, City city,
        General owner, CityNpcMenus.OpenMenu menu, ushort opcode, int sequence, IGameRepository? repository, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (opcode is (ushort)GameOpcode.SceneTaskAction or (ushort)GameOpcode.SceneTaskData)
        {
            // 0A0B rows are 13 bytes; 0A03 adds an u16 length and its payload (Info and Volunteer one byte).
            if (packet.Length < 13 || (opcode == (ushort)GameOpcode.SceneTaskData && packet.Length != 13) ||
                BinaryPrimitives.ReadInt32BigEndian(packet[9..]) != GeneralEntity)
                return false;
            var task = BinaryPrimitives.ReadUInt16BigEndian(packet[6..]);
            if (!menu.Rows.Contains(task) || CityNpcMenus.RequestFor(task) != opcode) return false;
            switch (task)
            {
                case CityNpcMenus.GeneralInfo:
                    result = GameProtocolResult.One(BuildInfo(sequence, owner.Model));
                    ConsoleLog.Info($"Game[{session.ConnectionId}] office of {owner.Name}: Info panel, catalog {owner.Model}.");
                    return true;
                case CityNpcMenus.Volunteer:
                    result = GameProtocolResult.One(CityCourtyardWireCodec.BuildVolunteer(sequence, CityCourtyardWireCodec.VolunteerNotTrusted));
                    ConsoleLog.Info($"Game[{session.ConnectionId}] office of {owner.Name}: Volunteer, not enough trust (trust is not kept).");
                    return true;
                case CityNpcMenus.SubmitMusouBoard:
                    var officer = OfficerOfTheDay(city, DateOnly.FromDateTime(DateTime.UtcNow));
                    result = GameProtocolResult.One(CityCourtyardWireCodec.BuildMusouBoard(sequence, 0, 0, checked((byte)officer.Model),
                        CityCourtyardWireCodec.FirstBoard));
                    ConsoleLog.Info($"Game[{session.ConnectionId}] office of {owner.Name}: Musou Board, 0 stamps, officer of the day {officer.Name}.");
                    return true;
                default:
                    return false;
            }
        }
        if (opcode == CityNpcMenus.CreateGuildRequest)
        {
            if (packet.Length != 11 || BinaryPrimitives.ReadInt32BigEndian(packet[7..]) != GeneralEntity ||
                !menu.Rows.Contains(CityNpcMenus.CreateGuild))
                return false;
            Steps.AddOrUpdate(session, new Pending(world, session.AccountId, session.CharacterId, menu.Scene, menu.EntityId, Step.GuildName));
            result = GameProtocolResult.One(CityCourtyardWireCodec.BuildGuildResult(opcode, sequence, 0));
            ConsoleLog.Info($"Game[{session.ConnectionId}] office of {owner.Name}: Create Guild, name prompt.");
            return true;
        }
        if (opcode == CityCourtyardWireCodec.GuildNameRequest)
        {
            if (packet.Length < 7 || packet[^1] != 0 || packet[6..^1].IndexOf((byte)0) >= 0 ||
                // Simple: the motto list leads back to the name, so another name may follow one that was accepted.
                !TakeStep(session, world, menu, Step.GuildName) &&
                !(GuildCreation.On && repository is not null && TakeStep(session, world, menu, Step.GuildForm)))
                return false;
            // testing.guildCreation simple: the guilds decide on the name (GuildCreation); off: its length alone.
            if (GuildCreation.On && repository is not null)
            {
                var code = GuildCreation.CheckName(session, packet[6..^1], repository);
                Steps.AddOrUpdate(session, new Pending(world, session.AccountId, session.CharacterId, menu.Scene, menu.EntityId,
                    code == 0 ? Step.GuildForm : Step.GuildName));
                result = GameProtocolResult.One(CityCourtyardWireCodec.BuildGuildResult(opcode, sequence, code));
                ConsoleLog.Info($"Game[{session.ConnectionId}] office of {owner.Name}: guild name answered with {code}.");
                return true;
            }
            var name = Encoding.UTF8.GetString(packet[6..^1]);
            var accepted = name.Length is > 0 and <= CityCourtyardWireCodec.GuildNameMaximum;
            Steps.AddOrUpdate(session, new Pending(world, session.AccountId, session.CharacterId, menu.Scene, menu.EntityId,
                accepted ? Step.GuildForm : Step.GuildName));
            result = GameProtocolResult.One(CityCourtyardWireCodec.BuildGuildResult(opcode, sequence,
                accepted ? 0 : CityCourtyardWireCodec.GuildNameRejected));
            ConsoleLog.Info($"Game[{session.ConnectionId}] office of {owner.Name}: guild name {(accepted ? "accepted" : "rejected")}.");
            return true;
        }
        if (opcode != CityCourtyardWireCodec.GuildFormRequest || packet.Length < 8 || packet[^2] != 0 ||
            !TakeStep(session, world, menu, Step.GuildForm))
            return false;
        // testing.guildCreation simple: the guild is formed (GuildCreation); off: refused.
        if (GuildCreation.On && repository is not null)
        {
            result = GuildCreation.Form(session, sequence, packet[6..^2], packet[^1], repository);
            return true;
        }
        result = GameProtocolResult.One(CityCourtyardWireCodec.BuildGuildResult(opcode, sequence, CityCourtyardWireCodec.GuildPartyRequired));
        ConsoleLog.Info($"Game[{session.ConnectionId}] office of {owner.Name}: guild not formed, a Party of 4 Lt. Colonels is required.");
        return true;
    }

    private static bool TakeStep(GameSessionContext session, WorldSnapshot world, CityNpcMenus.OpenMenu menu, Step step)
    {
        if (!Steps.TryGetValue(session, out var pending) || !ReferenceEquals(pending.World, world) || pending.Account != session.AccountId ||
            pending.Character != session.CharacterId || pending.Scene != menu.Scene || pending.Entity != menu.EntityId || pending.Step != step)
            return false;
        Steps.Remove(session);
        return true;
    }

    /// <summary>Post-processing of the existing handlers.</summary>
    public static GameProtocolResult Apply(GameSessionContext session, ReadOnlySpan<byte> request, GameProtocolResult response,
        WorldSnapshot world)
    {
        if (request.Length != 10 || session.AccountId <= 0 || session.CharacterId <= 0) return response;
        var opcode = (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(request);
        var value = BinaryPrimitives.ReadInt32BigEndian(request[6..]);
        if (opcode == GameOpcode.GameSync)
            return TryGetCity(value, out _) ? WithoutScriptedActors(session, response, value) : response;
        if (opcode != GameOpcode.SceneInteraction || !TryGetCity(session.CurrentSceneKey, out var city))
            return response;

        if (session.CurrentSceneKey == city.CourtyardKey)
        {
            var office = city.Offices.FirstOrDefault(candidate => city.Handle(candidate.Door) == value);
            if (office is not null && session.PendingSceneKey == city.OfficeKey)
            {
                Visits.AddOrUpdate(session, new Visit(world, session.AccountId, session.CharacterId, city, office));
                session.PendingSpawn = OfficeArrival();
                ConsoleLog.Info($"Game[{session.ConnectionId}] {city.Name} office door {office.Door}: " +
                    (office.Owner is null ? "empty office." : $"office of {office.Owner.Name}."));
                return response;
            }
            if (value == ShuWestExit && city.CourtyardKey == 0x00030309 && session.PendingSceneKey == 0)
                return WithWestExit(session, response, world);
            return response;
        }

        if (session.CurrentSceneKey == city.OfficeKey && value == city.OfficeExit && session.PendingSceneKey == city.CourtyardKey &&
            Visits.TryGetValue(session, out var visit) && visit.City == city && visit.Character == session.CharacterId)
        {
            session.PendingSpawn = DoorReturn(visit.Office);
            ConsoleLog.Info($"Game[{session.ConnectionId}] {city.Name} office exit: back at door {visit.Office.Door}.");
        }
        return response;
    }

    /// <summary>0A03: sequence, result 0, task 215 and the section 8 catalog id.</summary>
    public static byte[] BuildInfo(int sequence, ushort catalogId)
    {
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, GameOpcode.SceneTaskAction);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        writer.WriteUInt16(CityNpcMenus.GeneralInfo);
        writer.WriteByte(checked((byte)catalogId));
        return writer.ToArray();
    }

    private static GameProtocolResult WithoutScriptedActors(GameSessionContext session, GameProtocolResult response, int sceneKey)
    {
        if (response.Frames.Count == 0) return response;
        var packets = response.Frames[0].Packets;
        var kept = packets.Where(packet => packet.Length < 2 ||
            BinaryPrimitives.ReadUInt16BigEndian(packet) != (ushort)GameOpcode.RunStaticNpcScripts).ToArray();
        if (kept.Length == packets.Count) return response;
        ConsoleLog.Info($"Game[{session.ConnectionId}] courtyard/office 0x{sceneKey:X8}: scripted generals left out; generals keep their offices.");
        return new([response.Frames[0] with { Packets = kept }, .. response.Frames.Skip(1)]);
    }

    private static GameProtocolResult WithWestExit(GameSessionContext session, GameProtocolResult response, WorldSnapshot world)
    {
        if (!world.TryGetScene(ShuWestPlaza, out var destination) || response.Frames.Count != 1 ||
            response.Frames[0].Packets.Count != 1)
            return response;
        session.Lieutenants.ClearFarewell();
        session.ClickMenuOpen = false;
        session.PendingSceneKey = destination.Key;
        session.PendingSpawn = destination.Spawn;
        ConsoleLog.Info($"Game[{session.ConnectionId}] Shu Courtyard West exit: to {ShuWestPlaza}.");
        return new([GameOutboundFrame.One(GameWireCodec.BuildSceneTransition(destination)), response.Frames[0]]);
    }

    private static Office Door(int door, short x, short z, sbyte normalX, sbyte normalZ, General? owner) =>
        new(door, x, z, normalX, normalZ, owner);

    public static (short X, short Z) FromDoor(Office office, int along, int side)
    {
        ArgumentNullException.ThrowIfNull(office);
        var length = Math.Sqrt(office.NormalX * office.NormalX + office.NormalZ * office.NormalZ);
        var normalX = office.NormalX / length;
        var normalZ = office.NormalZ / length;
        return ((short)Math.Round(office.X + normalX * along - normalZ * side),
            (short)Math.Round(office.Z + normalZ * along + normalX * side));
    }

    private static CityNpc Official(int entity, string label, ushort name, ushort role, ushort model, City city, int dx, int dz)
    {
        var x = (short)(city.CentreX + dx);
        var z = (short)(city.CentreZ + dz);
        return new CityNpc(entity, label, name, role, model, x, z,
            CityNpcRoster.HeadingToward(city.CentreX, city.CentreZ, x, z), CityNpcClick.Menu);
    }
}
