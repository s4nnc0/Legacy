using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Diagnostics;
using Legacy.Server.Protocol;
using Legacy.Server.World;

namespace Legacy.Server.Game;

/// <summary>Row menus of the town service NPCs.</summary>
public static class CityNpcMenus
{
    public const ushort Melee = 61;
    public const ushort Campaign = 63;
    public const ushort MockBattle = 68;
    public const ushort ExecuteQuest = 69;
    public const ushort Quest = 180;
    public const ushort QuestList = 191; // "Quest" of the Bar Manager
    public const ushort Arena = 259;
    public const ushort Showdown = 286;
    public const ushort ShowdownList = 308; // Same class and request as Showdown
    public const ushort QuickMelee = 333;
    public const ushort Purchase = 113;
    public const ushort Sell = 114; // No task class: a submenu parent only
    public const ushort SellWeapons = 115;
    public const ushort SellGear = 116; // Same class and request
    public const ushort SellItems = 117; // Same class and request
    public const ushort SellGems = 225; // Same class and request

    public const ushort Temper = 105;
    public const ushort MaxTemper = 456; // Same class as Temper
    public const ushort ActivateWeapon = 108;
    public const ushort Modify = 227; // No task class: submenu parent
    public const ushort DetailedModification = 228;
    public const ushort SimpleModification = 229;
    public const ushort Repair = 232; // No task class: submenu parent
    public const ushort RepairTemper = 319;
    public const ushort ElementalRepair = 320;
    public const ushort MaxTemperRepair = 457;
    public const ushort RemoveTempering = 235;
    public const ushort ExpertGrinding = 383;
    public const ushort ActivateGear = 192;
    public const ushort RepairGear = 321;
    // Antiques Dealer
    public const ushort AntiquesPurchase = 122; // No task class: submenu parent
    public const ushort AntiquesItems = 123;
    public const ushort AntiquesGear = 124;
    public const ushort AntiquesFurniture = 125;
    public const ushort AntiquesGems = 226; // Same class as Items
    public const ushort GardeningSupplies = 422; // Same class as Furniture
    public const ushort Remodel = 121;
    public const ushort RemodelGarden = 421; // Same class and request
    public const ushort Expand = 206;
    public const ushort YardExpansion = 458;
    public const ushort BrokerPurchase = 127; // No task class: submenu parent
    public const ushort BrokerWeapons = 128;
    public const ushort BrokerGear = 129;
    public const ushort BrokerItems = 130;
    public const ushort BrokerListing = 131; // No task class: submenu parent
    public const ushort ListWeapons = 132;
    public const ushort ListGear = 133;
    public const ushort ListItems = 134;

    // Courtyard (class, start -> request)
    public const ushort Training = 214;
    public const ushort Introduce = 260;
    public const ushort JoinGuild = 378;
    public const ushort GuildInviteSettings = 379;
    // General in his office
    public const ushort GeneralInfo = 215;
    public const ushort Volunteer = 178;
    public const ushort SubmitMusouBoard = 315;
    public const ushort CreateGuild = 244;
    // Beautician and Peach Nymph
    public const ushort BeautyTreatment = 385;
    public const ushort MakeUp = 386;
    public const ushort Teleport = 401;

    /// <summary>Menu key of a general in his office; not a wire role code.</summary>
    public const ushort OfficeGeneral = 0x8001;

    public const ushort TrainingRequest = 0x1901; // Sequence, u16 task, u8 mode, u32 target
    public const ushort CreateGuildRequest = 0x0C13; // Sequence, u8 mode, u32 target

    // House requests of the Antiques Dealer: u32 sequence and the NPC target (10 bytes).
    public const ushort RemodelRequest = 0x0919;
    public const ushort ExpandRequest = 0x0915;
    public const ushort YardExpansionRequest = 0x0938;

    public const ushort BattleRequest = 0x0801;
    public const ushort ExecuteQuestRequest = 0x110F; // Sequence and u32 target (10 bytes)
    public const ushort QuickMeleeRequest = 0x0817;
    public const ushort ArenaRequest = 0x1C01;
    public const ushort ShowdownRequest = 0x1D01;

    public const int NoCampaignUnderway = unchecked((int)0xFFFF0B75);
    public const int BattleUnavailable = unchecked((int)0xFFFF1079);

    /// <summary>A top-level row; a row with children is a submenu parent and runs no task itself.</summary>
    public sealed record MenuRow(ushort Command, IReadOnlyList<ushort> Children)
    {
        public MenuRow(ushort command) : this(command, []) { }
    }

    public sealed record OpenMenu(WorldSnapshot World, int Account, int Character, int Scene, int EntityId,
        IReadOnlyList<ushort> Rows);

    private static readonly ConditionalWeakTable<GameSessionContext, OpenMenu> Menus = new();

    public static IReadOnlyList<ushort>? RowsFor(ushort roleCode) => roleCode switch
    {
        254 => [QuickMelee], // Melee Receptionist
        7 => [Melee, Campaign, Quest],
        238 => [Showdown, ShowdownList, Arena], // Sergeant (at Arms)
        3 => [Purchase, SellWeapons, SellGear, SellItems, SellGems, Quest],
        1 => [Temper, MaxTemper, ActivateWeapon, DetailedModification, SimpleModification, RepairTemper,
            ElementalRepair, MaxTemperRepair, RemoveTempering, Quest],
        2 when TailorGearPreview.Enabled => [BrokerGear, ActivateGear, RepairGear, Quest],
        2 => [ActivateGear, RepairGear, Quest],
        5 => [AntiquesItems, AntiquesGear, AntiquesFurniture, AntiquesGems, GardeningSupplies, Remodel, RemodelGarden,
            Expand, YardExpansion, Quest], // Antiques Dealer
        6 => [BrokerWeapons, BrokerGear, BrokerItems, ListWeapons, ListGear, ListItems],
        // testing.progression retail: the Clerk's third row Quest after Mock Battle and Execute Quest, drawn as the list 191 by
        // Game.Scenario.QuestBoard.Layout.
        CityNpcRoster.ClerkRole when Legacy.Server.Configuration.ProgressionRules.Retail => [MockBattle, ExecuteQuest, Quest],
        CityNpcRoster.ClerkRole => [MockBattle, ExecuteQuest], // Registry rows of the Clerk class pair
        CityNpcRoster.BarManagerRole or CityNpcRoster.BarkeepRole => [QuestList], // Tavern: "contract Quests" (270137)
        CityNpcRoster.BeauticianRole => [BeautyTreatment, MakeUp],
        CityNpcRoster.PeachNymphRole => [Teleport],
        CityCourtyard.InstructorRole => [Training, Quest],
        CityCourtyard.ProctorRole => [Quest],
        CityCourtyard.PreceptorRole => [Quest],
        CityCourtyard.AdministratorRole => [Introduce, JoinGuild, GuildInviteSettings],
        OfficeGeneral => [GeneralInfo, Volunteer, SubmitMusouBoard, CreateGuild, Quest],
        _ => null,
    };

    /// <summary>The menu as drawn.</summary>
    public static IReadOnlyList<MenuRow>? LayoutFor(ushort roleCode) => roleCode switch
    {
        1 when WeaponShop.AtBlacksmith => WeaponShop.WithWeapons(LayoutFor),
        3 => [new(Purchase), new(Sell, [SellWeapons, SellGear, SellItems, SellGems]), new(Quest)],
        1 when BlacksmithGrinding.AtBlacksmith => [new(Temper), new(ExpertGrinding), new(MaxTemper), new(ActivateWeapon),
            new(Modify, [DetailedModification, SimpleModification]), new(Repair, [RepairTemper, ElementalRepair, MaxTemperRepair]),
            new(RemoveTempering), new(Quest)],
        1 => [new(Temper), new(MaxTemper), new(ActivateWeapon), new(Modify, [DetailedModification, SimpleModification]),
            new(Repair, [RepairTemper, ElementalRepair, MaxTemperRepair]), new(RemoveTempering), new(Quest)],
        2 when TailorGearPreview.Enabled => [new(BrokerGear), new(ActivateGear), new(RepairGear), new(Quest)],
        2 => [new(ActivateGear), new(RepairGear), new(Quest)],
        5 when HouseForge.OreAtAntiques => [new(AntiquesPurchase, [AntiquesItems, AntiquesGear, AntiquesFurniture, AntiquesGems,
            GardeningSupplies, ForgeWireCodec.OreTask]), new(Remodel), new(RemodelGarden), new(Expand), new(YardExpansion), new(Quest)],
        5 => [new(AntiquesPurchase, [AntiquesItems, AntiquesGear, AntiquesFurniture, AntiquesGems, GardeningSupplies]),
            new(Remodel), new(RemodelGarden), new(Expand), new(YardExpansion), new(Quest)],
        6 => [new(BrokerPurchase, [BrokerWeapons, BrokerGear, BrokerItems]), new(BrokerListing, [ListWeapons, ListGear, ListItems])],
        _ => RowsFor(roleCode)?.Select(row => new MenuRow(row)).ToArray(),
    };

    /// <summary>Request opcode the task class of a row sends.</summary>
    public static ushort RequestFor(ushort task) => task switch
    {
        Melee or Campaign or MockBattle => BattleRequest,
        ExecuteQuest => ExecuteQuestRequest,
        QuickMelee => QuickMeleeRequest,
        Arena => ArenaRequest,
        Showdown or ShowdownList => ShowdownRequest,
        Remodel or RemodelGarden => RemodelRequest,
        Expand => ExpandRequest,
        YardExpansion => YardExpansionRequest,
        Training => TrainingRequest,
        CreateGuild => CreateGuildRequest,
        GeneralInfo or Volunteer => (ushort)GameOpcode.SceneTaskAction,
        // Opened by the client itself; no request reaches the server.
        JoinGuild or GuildInviteSettings => 0,
        ExpertGrinding when BlacksmithGrinding.AtBlacksmith => (ushort)GameOpcode.SceneTaskData,
        ForgeWireCodec.OreTask when HouseForge.OreAtAntiques => (ushort)GameOpcode.SceneTaskData,
        Quest or QuestList or BeautyTreatment or MakeUp or Teleport or Purchase or SellWeapons or SellGear or SellItems or SellGems or Temper or MaxTemper or ActivateWeapon or
            DetailedModification or SimpleModification or RepairTemper or ElementalRepair or MaxTemperRepair or RemoveTempering or
            ActivateGear or RepairGear or AntiquesItems or AntiquesGear or AntiquesFurniture or AntiquesGems or GardeningSupplies or
            BrokerWeapons or BrokerGear or BrokerItems or ListWeapons or ListGear or ListItems or SubmitMusouBoard or
            Introduce => (ushort)GameOpcode.SceneTaskData,
        _ => throw new ArgumentOutOfRangeException(nameof(task)),
    };

    public static GameProtocolResult Open(GameSessionContext session, WorldSnapshot world, int sceneKey, int sequence,
        CityNpc npc, IReadOnlyList<MenuRow> layout)
    {
        // testing.progression retail: the Quest row of the Market NPCs, the Marshal and the Clerk is the list 191
        // (Game.Scenario.QuestBoard.Layout).
        if (Legacy.Server.Configuration.ProgressionRules.Retail) layout = Legacy.Server.Game.Scenario.QuestBoard.Layout(npc.MenuKey, layout);
        var rows = layout.SelectMany(row => row.Children.Count == 0 ? [row.Command] : row.Children).ToArray();
        Menus.AddOrUpdate(session, new OpenMenu(world, session.AccountId, session.CharacterId, sceneKey, npc.EntityId, rows));
        ConsoleLog.Info($"Game[{session.ConnectionId}] town NPC {npc.Label} 0x{npc.EntityId:X8}: menu {string.Join(", ", rows)}.");
        return GameProtocolResult.One(BuildMenu(sequence, layout));
    }

    /// <summary>Any other town NPC click replaces the remembered menu.</summary>
    public static void Forget(GameSessionContext session) => Menus.Remove(session);

    public static bool TryGetOpen(GameSessionContext session, out OpenMenu menu) => Menus.TryGetValue(session, out menu!);

    /// <summary>10:1 with submenus.</summary>
    public static byte[] BuildMenu(int requestId, IReadOnlyList<MenuRow> layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var children = layout.SelectMany(row => row.Children).ToArray();
        var total = layout.Count + children.Length;
        if (layout.Count == 0 || total > ClickMenu.MaximumRows ||
            layout.Select(row => row.Command).Concat(children).Any(command => command > 489))
            throw new ArgumentOutOfRangeException(nameof(layout));
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, GameOpcode.SceneMenu);
        writer.WriteInt32(requestId);
        writer.WriteInt32(0);
        writer.WriteByte((byte)total);
        var next = layout.Count;
        foreach (var row in layout)
        {
            writer.WriteUInt16(row.Command);
            if (row.Children.Count == 0)
            {
                writer.WriteByte(0);
                continue;
            }
            writer.WriteByte(1);
            writer.WriteByte((byte)row.Children.Count);
            foreach (var _ in row.Children) writer.WriteByte((byte)next++);
        }
        foreach (var child in children)
        {
            writer.WriteUInt16(child);
            writer.WriteByte(0);
        }
        return writer.ToArray();
    }

    /// <summary>Answers a row request of the open menu.</summary>
    public static bool TryAnswer(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (packet.Length != 13 || !Menus.TryGetValue(session, out var menu)) return false;
        var opcode = BinaryPrimitives.ReadUInt16BigEndian(packet);
        if (opcode is not (BattleRequest or QuickMeleeRequest or ArenaRequest or ShowdownRequest or TrainingRequest or
            (ushort)GameOpcode.SceneTaskData))
            return false;
        if (packet.Length != 13) return false;
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        var task = BinaryPrimitives.ReadUInt16BigEndian(packet[6..]);
        var mode = packet[8];
        var target = BinaryPrimitives.ReadInt32BigEndian(packet[9..]);
        if (!ReferenceEquals(menu.World, world) || session.AccountId != menu.Account || session.CharacterId != menu.Character ||
            session.CurrentSceneKey != menu.Scene || session.PendingSceneKey != 0 || target != menu.EntityId ||
            !menu.Rows.Contains(task) || RequestFor(task) != opcode)
            return false;
        result = GameProtocolResult.One(BuildRefusal(opcode, sequence, task));
        ConsoleLog.Info($"Game[{session.ConnectionId}] town NPC 0x{target:X8} row {task} (0x{opcode:X4}, mode {mode}): refused, service not available.");
        return true;
    }

    public static bool IsHouseRequest(ushort opcode) => opcode is RemodelRequest or ExpandRequest or YardExpansionRequest;

    /// <summary>Answers a 10-byte house request sent by a row of the open Antiques Dealer menu.</summary>
    public static bool TryAnswerHouse(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (packet.Length != 10 || !Menus.TryGetValue(session, out var menu)) return false;
        var opcode = BinaryPrimitives.ReadUInt16BigEndian(packet);
        if (!IsHouseRequest(opcode)) return false;
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        var target = BinaryPrimitives.ReadInt32BigEndian(packet[6..]);
        if (!ReferenceEquals(menu.World, world) || session.AccountId != menu.Account || session.CharacterId != menu.Character ||
            session.CurrentSceneKey != menu.Scene || session.PendingSceneKey != 0 || target != menu.EntityId ||
            !menu.Rows.Any(row => RequestFor(row) == opcode))
            return false;
        var task = menu.Rows.First(row => RequestFor(row) == opcode);
        result = GameProtocolResult.One(BuildRefusal(opcode, sequence, task));
        ConsoleLog.Info($"Game[{session.ConnectionId}] town NPC 0x{target:X8} row {task} (0x{opcode:X4}): refused, service not available.");
        return true;
    }

    /// <summary>0801/0817/1C01/1D01: sequence and result only.</summary>
    public static byte[] BuildRefusal(ushort opcode, int sequence, ushort task)
    {
        if (opcode == 0 || RequestFor(task) != opcode) throw new ArgumentOutOfRangeException(nameof(opcode));
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(opcode);
        writer.WriteInt32(sequence);
        writer.WriteInt32(task switch
        {
            Campaign => NoCampaignUnderway,
            Melee or QuickMelee or MockBattle => BattleUnavailable,
            _ => -1,
        });
        if (opcode is (ushort)GameOpcode.SceneTaskData or (ushort)GameOpcode.SceneTaskAction) writer.WriteUInt16(task);
        return writer.ToArray();
    }
}
