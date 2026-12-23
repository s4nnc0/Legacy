using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Battle;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;
using Legacy.Server.World;

namespace Legacy.Server.Game;

/// <summary>
/// Panels of the Tailor (Activate, Repair), the Broker (Purchase ▸ Weapons/Gear/Items, Broker ▸ Weapons/Gear/Items) and the Quest row of
/// the Market NPCs.
/// </summary>
public static class CityMarketServices
{
    public const ushort BlacksmithRole = 1;
    public const ushort TailorRole = 2;
    public const ushort MerchantRole = 3;
    public const ushort AntiquesDealerRole = 5;
    public const ushort BrokerRole = 6;

    private const int LoggedBytes = 192;

    private sealed record OpenPanel(WorldSnapshot World, int Account, int Character, int Scene, int Target, ushort Task);

    private static readonly ConditionalWeakTable<GameSessionContext, OpenPanel> Panels = new();

    /// <summary>The Market NPC roles whose menus carry the row.</summary>
    public static IReadOnlyList<ushort> RolesFor(ushort task) => task switch
    {
        CityMarketWindowWireCodec.ActivateGearTask or CityMarketWindowWireCodec.RepairGearTask => [TailorRole],
        CityMarketWindowWireCodec.QuestTask => [BlacksmithRole, TailorRole, MerchantRole, AntiquesDealerRole,
            CityCourtyard.InstructorRole, CityCourtyard.ProctorRole, CityCourtyard.PreceptorRole, CityNpcMenus.OfficeGeneral],
        CityMarketWindowWireCodec.BrokerWeaponsTask or CityMarketWindowWireCodec.BrokerGearTask or
            CityMarketWindowWireCodec.BrokerItemsTask or CityMarketWindowWireCodec.ListWeaponsTask or
            CityMarketWindowWireCodec.ListGearTask or CityMarketWindowWireCodec.ListItemsTask => [BrokerRole],
        _ => [],
    };

    /// <summary>True when the open menu belongs to this NPC in the current scene and lists the row; role is the menu key.</summary>
    public static bool IsOpenRow(GameSessionContext session, WorldSnapshot world, int target, ushort task, ushort role) =>
        session.PendingSceneKey == 0 && CityNpcMenus.TryGetOpen(session, out var menu) &&
        ReferenceEquals(menu.World, world) && menu.Account == session.AccountId && menu.Character == session.CharacterId &&
        menu.Scene == session.CurrentSceneKey && menu.EntityId == target && menu.Rows.Contains(task) &&
        CityNpcRoster.TryFind(session, menu.Scene, target, out var npc) && npc.MenuKey == role;

    public static bool TryProcess(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, ClientWeaponCatalog weapons, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (packet.Length < 2 || session.AccountId <= 0 || session.CharacterId <= 0)
            return false;
        var opcode = (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(packet);
        if (opcode == GameOpcode.NpcInteraction)
        {
            Panels.Remove(session);
            return false;
        }
        if (opcode == GameOpcode.SceneTaskData && packet.Length == 13)
            return TryOpen(session, packet, world, repository, weapons, out result);
        if (!Panels.TryGetValue(session, out var panel) || !ReferenceEquals(panel.World, world) ||
            panel.Account != session.AccountId || panel.Character != session.CharacterId ||
            panel.Scene != session.CurrentSceneKey || session.PendingSceneKey != 0)
            return false;
        if (opcode == GameOpcode.SceneTaskAction && packet.Length >= 13)
        {
            var task = BinaryPrimitives.ReadUInt16BigEndian(packet[6..]);
            var target = BinaryPrimitives.ReadInt32BigEndian(packet[9..]);
            if (task != panel.Task || target != panel.Target)
                return false;
            var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
            result = GameProtocolResult.One(CityMarketWindowWireCodec.BuildActionRefusal(sequence, task));
            ConsoleLog.Info($"Game[{session.ConnectionId}] Market panel task {task} action {sequence} refused, " +
                $"not supported ({packet.Length} bytes): {Hex(packet)}.");
            return true;
        }
        if (MarketPanelPolicy.YieldsUnknown && !Enum.IsDefined(opcode))
            return false;
        if (Enum.IsDefined(opcode))
            return false;
        ConsoleLog.Warning($"Game[{session.ConnectionId}] Market panel task {panel.Task} sent unknown request 0x{(ushort)opcode:X4} " +
            $"({packet.Length} bytes), left unanswered: {Hex(packet)}.");
        return true;
    }

    /// <summary>The task of the panel open for this session in its current scene (<see cref="MarketPanelPolicy"/>).</summary>
    internal static bool TryGetOpenPanel(GameSessionContext session, WorldSnapshot world, out ushort task)
    {
        task = 0;
        if (!Panels.TryGetValue(session, out var panel) || !ReferenceEquals(panel.World, world) ||
            panel.Account != session.AccountId || panel.Character != session.CharacterId ||
            panel.Scene != session.CurrentSceneKey || session.PendingSceneKey != 0)
            return false;
        task = panel.Task;
        return true;
    }

    private static bool TryOpen(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, ClientWeaponCatalog weapons, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        var task = BinaryPrimitives.ReadUInt16BigEndian(packet[6..]);
        var target = BinaryPrimitives.ReadInt32BigEndian(packet[9..]);
        if (!TownFixes.OpensMarshalQuest(session, world, target, task))
        if (!RolesFor(task).Any(role => IsOpenRow(session, world, target, task, role)))
            return false;
        var character = repository.GetCharacter(session.AccountId, session.CharacterId);
        var economy = (repository as ICharacterEconomyRepository)?.GetEconomy(session.AccountId, session.CharacterId);
        if (character is null || economy is null)
            return false;

        byte[] reply;
        string contents;
        try
        {
            (reply, contents) = task switch
            {
                CityMarketWindowWireCodec.ActivateGearTask =>
                    (CityMarketWindowWireCodec.BuildActivateGear(sequence, economy.Gold, character.Gender), "no locked gear"),
                CityMarketWindowWireCodec.RepairGearTask =>
                    (NpcServiceWireCodec.BuildEmptyCatalog(sequence, NpcServiceWireCodec.TailorTask), "no gear to repair"),
                CityMarketWindowWireCodec.QuestTask =>
                    (CityMarketWindowWireCodec.BuildQuestOffer(sequence), "no quests taken"),
                CityMarketWindowWireCodec.BrokerWeaponsTask or CityMarketWindowWireCodec.BrokerGearTask or
                    CityMarketWindowWireCodec.BrokerItemsTask =>
                    (CityMarketWindowWireCodec.BuildBrokerSearch(sequence, task, economy.Gold), "search, no listings"),
                CityMarketWindowWireCodec.ListWeaponsTask =>
                    (CityMarketWindowWireCodec.BuildWeaponListing(sequence, economy.Gold, OwnedWeapons(character, weapons)),
                        $"{character.Weapons.Count} owned weapons"),
                CityMarketWindowWireCodec.ListGearTask =>
                    (CityMarketWindowWireCodec.BuildGearListing(sequence, economy.Gold, character.Gender), "no tradable gear"),
                CityMarketWindowWireCodec.ListItemsTask =>
                    (CityMarketWindowWireCodec.BuildItemListing(sequence, economy), $"{economy.OccupiedItemTypes} item types held"),
                _ => throw new ArgumentOutOfRangeException(nameof(task)),
            };
        }
        catch (Exception exception) when (exception is InvalidDataException or ArgumentException or InvalidOperationException)
        {
            result = GameProtocolResult.One(CityNpcMenus.BuildRefusal((ushort)GameOpcode.SceneTaskData, sequence, task));
            ConsoleLog.Warning($"Game[{session.ConnectionId}] Market panel task {task} refused: {exception.Message}");
            return true;
        }
        Panels.AddOrUpdate(session, new OpenPanel(world, session.AccountId, session.CharacterId, session.CurrentSceneKey, target, task));
        result = GameProtocolResult.One(reply);
        ConsoleLog.Info($"Game[{session.ConnectionId}] Market NPC 0x{target:X8} task {task} panel: {contents}, gold {economy.Gold} ({reply.Length} bytes).");
        return true;
    }

    private static IReadOnlyList<ArmoryRosterEntry> OwnedWeapons(Character character, ClientWeaponCatalog catalog)
    {
        if (BrokerWeaponListing.ListsEveryCopy)
            return BrokerWeaponListing.Rows(character, catalog);
        if (ArmorySlots.Active) { if (character.Weapons.Count > ArmorySlots.Capacity || (character.EquippedWeaponInstanceId != 0 && character.Weapons.All(instance => instance.Id != character.EquippedWeaponInstanceId))) throw new InvalidDataException("Owned weapon count or equipped instance is invalid."); } else
        if (character.Weapons.Count > ClientWeaponCatalog.ArmoryStorageCapacity ||
            (character.EquippedWeaponInstanceId != 0 &&
             character.Weapons.All(instance => instance.Id != character.EquippedWeaponInstanceId)))
            throw new InvalidDataException("Owned weapon count or equipped instance is invalid.");
        var ids = new HashSet<int>();
        return character.Weapons.OrderBy(instance => instance.Id == character.EquippedWeaponInstanceId ? 0 : 1)
            .ThenBy(instance => instance.Id).Select(instance =>
            {
                instance.Validate();
                if (!ids.Add(instance.Id) || !catalog.TryGetReleased(instance.CatalogId, out var definition))
                    throw new InvalidDataException("An owned weapon instance is duplicated, unavailable or unreleased.");
                return new ArmoryRosterEntry(WeaponUsageRule.Project(instance), definition);
            }).ToArray();
    }

    private static string Hex(ReadOnlySpan<byte> packet) =>
        Convert.ToHexString(packet[..Math.Min(packet.Length, LoggedBytes)]) + (packet.Length > LoggedBytes ? "…" : "");
}
