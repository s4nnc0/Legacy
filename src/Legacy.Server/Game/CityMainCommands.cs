using System.Buffers.Binary;
using Legacy.Server.Battle;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;
using Legacy.Server.Protocol;
using Legacy.Server.World;

namespace Legacy.Server.Game;

/// <summary>Answers for the rows of the Main Commands menu.</summary>
public static class CityMainCommands
{
    public const ushort LogOut = 0x0302;
    public const ushort CharacterPanel = 0x0312;
    public const ushort WeaponsTask = 4;
    public const ushort GearTask = 5;
    public const int CharacterRecordLength = 394;
    public const int UnableToProcess = unchecked((int)0xFFFF1514);

    public static readonly IReadOnlySet<ushort> EmptyAnswers = new HashSet<ushort>
    {
        0x1401, 0x1409, 0x140E, 0x140F, 0x0A65, 0x0322, 0x0410, 0x0411, 0x0414, 0x0415,
        0x093A, 0x093B, 0x093C, 0x093F, 0x0941, 0x0926, 0x1F0F, 0x033D,
    };

    public static readonly IReadOnlySet<ushort> Refused = new HashSet<ushort> { 0x0315, 0x0316, 0x1802, 0x040F, 0x0344 };

    public const ushort GemsShelf = 224, SpecialShelf = 230, SupportShelf = 231, TownShelf = 306, RawShelf = 451, OldCoinsShelf = 400,
        ItemShelf = 473;

    public static readonly IReadOnlyDictionary<ushort, int> Shelves = new Dictionary<ushort, int>
    {
        [GemsShelf] = 5, [SpecialShelf] = 110, [SupportShelf] = 110, [TownShelf] = 110, [RawShelf] = 110, [ItemShelf] = 110, [OldCoinsShelf] = 24,
    };

    private static ClientGearCatalog? _gear;

    /// <summary>The installed client's gear catalog, for the Gear roster.</summary>
    public static void UseGearCatalog(ClientGearCatalog gear) => _gear = gear ?? throw new ArgumentNullException(nameof(gear));

    public static readonly IReadOnlySet<ushort> RefusedTasks = new HashSet<ushort> { 7, 44, 209, 220, 221, 301, 412, 415, 488, 489 };

    public static bool TryProcess(GameSessionContext session, ReadOnlySpan<byte> packet, IGameRepository repository,
        ClientWeaponCatalog weapons, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (packet.Length < 6 || session.AccountId <= 0 || session.CharacterId <= 0)
            return false;
        var opcode = BinaryPrimitives.ReadUInt16BigEndian(packet);
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        if (opcode == LogOut)
        {
            ConsoleLog.Info($"Game[{session.ConnectionId}] Main Commands: Log Out.");
            result = GameProtocolResult.One(BuildResult(opcode, sequence, 0));
            return true;
        }
        if (opcode == CharacterPanel && packet.Length == 6)
        {
            ConsoleLog.Info($"Game[{session.ConnectionId}] Main Commands: Character record of entity 0x{GameWireCodec.PlayerEntityId:X}.");
            // testing.progression retail: the stored Honor, Gold, Payday, Fame, Officer, Status, title, Ore and domestic skills
            // (Game.Scenario.RetailProgressPackets).
            if (Legacy.Server.Configuration.ProgressionRules.Retail) result = GameProtocolResult.One(Legacy.Server.Game.Scenario.RetailProgressPackets.CharacterRecord(session, sequence, repository)); else
            // testing.supportEffects total: the same record with the Honor of the Arena and Melee records (Game/CharacterHonorTotal.cs).
            if (CharacterInfoRecord.FillsGold && Legacy.Server.Battle.SupportEffects.Total) result = GameProtocolResult.One(CharacterHonorTotal.Fill(session, CharacterInfoRecord.Build(session, sequence, repository), repository)); else
            if (CharacterInfoRecord.FillsGold) result = GameProtocolResult.One(CharacterInfoRecord.Build(session, sequence, repository)); else
            result = GameProtocolResult.One(BuildCharacterRecord(sequence));
            // testing.communicationSettings retail: the character's own Contact, Away, Invite and Self-Introduction in whichever record was
            // built.
            if (CommunicationSettings.On) result = CommunicationSettings.WithOwn(session, result, repository);
            return true;
        }
        // testing.mainCommands retail: the pages that open on result 1, Situation (14 01, 14 02) and the Force rows (14 09, 14 0E, 14 0F).
        if (MainCommandPages.On && MainCommandPages.TryProcess(session, opcode, sequence, packet, repository, out result)) return true;
        if (EmptyAnswers.Contains(opcode) || Refused.Contains(opcode))
        {
            var refused = Refused.Contains(opcode);
            ConsoleLog.Info($"Game[{session.ConnectionId}] Main Commands: 0x{opcode:X4} {(refused ? "refused" : "answered empty")}.");
            result = GameProtocolResult.One(BuildResult(opcode, sequence, refused ? UnableToProcess : 0));
            return true;
        }
        if (opcode != (ushort)GameOpcode.SceneTaskData || packet.Length != 13)
            return false;
        var task = BinaryPrimitives.ReadUInt16BigEndian(packet[6..]);
        var mode = packet[8];
        if (Shelves.TryGetValue(task, out var slots))
        {
            var economy = repository is ICharacterEconomyRepository economies ? economies.GetEconomy(session.AccountId, session.CharacterId) : null;
            var held = economy is null ? [] : ShelfItems(task, economy.Items, slots);
            // testing.progression retail: the Old Coins shelf shows the held coins.
            if (task == OldCoinsShelf && Legacy.Server.Configuration.ProgressionRules.Retail) held = Legacy.Server.Game.Scenario.SpoilsReport.CoinShelf(repository, session.AccountId, session.CharacterId);
            ConsoleLog.Info($"Game[{session.ConnectionId}] Main Commands: shelf {task}, {held.Count} of {slots} slots held.");
            result = GameProtocolResult.One(BuildShelf(sequence, task, slots, held));
            return true;
        }
        if (task == GearTask)
        {
            result = GameProtocolResult.One(BuildGear(session, sequence, repository));
            return true;
        }
        if (session.ClickMenuOpen)
            return false;
        // testing.cooking recipes: Info ▸ Personal ▸ Recipe; refused as below while the client's recipes or the character's items are not
        // read.
        if (Cooking.On && task == Cooking.RecipeTask && Cooking.TryRecipes(session, sequence, repository, out result)) return true;
        if (RefusedTasks.Contains(task))
        {
            ConsoleLog.Info($"Game[{session.ConnectionId}] Main Commands: task {task} refused, no data kept.");
            result = GameProtocolResult.One(BuildTaskRefusal(sequence, task));
            return true;
        }
        if (task != WeaponsTask)
            return false;
        result = GameProtocolResult.One(BuildWeapons(session, sequence, mode, repository, weapons));
        return true;
    }

    private static byte[] BuildWeapons(GameSessionContext session, int sequence, byte mode, IGameRepository repository,
        ClientWeaponCatalog weapons)
    {
        var character = repository.GetCharacter(session.AccountId, session.CharacterId);
        if (TestingArsenal.TryWeaponsPage(session, character, sequence, weapons, out var arsenal))
            return arsenal;
        if (ArmorySlots.Active) { if (character is null || character.Weapons.Count > ArmorySlots.Capacity) return BuildTaskRefusal(sequence, WeaponsTask); } else
        if (character is null || character.Weapons.Count > ClientWeaponCatalog.ArmoryStorageCapacity)
            return BuildTaskRefusal(sequence, WeaponsTask);
        var entries = new List<ArmoryRosterEntry>();
        foreach (var instance in character.Weapons.OrderBy(i => i.Id == character.EquippedWeaponInstanceId ? 0 : 1).ThenBy(i => i.Id))
        {
            if (!weapons.TryGetReleased(instance.CatalogId, out var definition))
                return BuildTaskRefusal(sequence, WeaponsTask);
            entries.Add(new ArmoryRosterEntry(WeaponUsageRule.Project(WeaponUpgradeValues.Project(instance)), definition));
        }
        byte[] packet;
        try
        {
            packet = ArmoryWireCodec.BuildRoster(sequence, entries).Packet;
        }
        catch (ArgumentException exception)
        {
            ConsoleLog.Warning($"Game[{session.ConnectionId}] Main Commands: Weapons not built: {exception.Message}");
            return BuildTaskRefusal(sequence, WeaponsTask);
        }
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(10), WeaponsTask);
        packet[12] = mode;
        ConsoleLog.Info($"Game[{session.ConnectionId}] Main Commands: Weapons, {entries.Count} weapon(s).");
        return packet;
    }

    public static byte[] BuildResult(ushort opcode, int sequence, int resultCode)
    {
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(opcode);
        writer.WriteInt32(sequence);
        writer.WriteInt32(resultCode);
        return writer.ToArray();
    }

    /// <summary>The held stacks a shelf shows, lowest id first.</summary>
    public static IReadOnlyList<ItemStack> ShelfItems(ushort task, IReadOnlyList<ItemStack> items, int slots)
    {
        ArgumentNullException.ThrowIfNull(items);
        return items.Where(item => item.Quantity > 0 && IsOnShelf(task, item.ItemId)).OrderBy(item => item.ItemId).Take(slots).ToArray();
    }

    public static bool IsOnShelf(ushort task, ushort itemId)
    {
        var gem = itemId is >= 1 and <= 5;
        if (itemId == 0 || CityItemCategories.Of(itemId) is not { } category)
            return false;
        return task switch
        {
            GemsShelf => gem,
            SpecialShelf => !gem && category == CityItemCategories.Special,
            SupportShelf => !gem && category == CityItemCategories.Support,
            TownShelf => CityItemCategories.IsTown(category),
            RawShelf => category == CityItemCategories.Raw,
            _ => false,
        };
    }

    public static byte[] BuildShelf(int sequence, ushort task, int slots, IReadOnlyList<ItemStack>? held = null)
    {
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, GameOpcode.SceneTaskData);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        writer.WriteUInt16(task);
        writer.WriteByte(0);
        writer.WriteByte(0);
        // The two header bytes just written: 0, 0 under five.
        if (ItemStacks.Active) writer = ItemStacks.WithShelfHeader(writer, task);
        for (var slot = 0; slot < slots; slot++)
        {
            if (held is not null && slot < held.Count)
            {
                writer.WriteUInt16(held[slot].ItemId);
                writer.WriteByte((byte)Math.Clamp(held[slot].Quantity, 0, byte.MaxValue));
            }
            else
            {
                writer.WriteUInt16(0);
                writer.WriteByte(0);
            }
        }
        return writer.ToArray();
    }

    public static byte[] BuildCharacterRecord(int sequence)
    {
        var record = new byte[CharacterRecordLength];
        BinaryPrimitives.WriteInt32BigEndian(record, GameWireCodec.PlayerEntityId);
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(CharacterPanel);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        writer.WriteUInt16(CharacterRecordLength);
        writer.WriteBytes(record);
        return writer.ToArray();
    }

    private static byte[] BuildGear(GameSessionContext session, int sequence, IGameRepository repository)
    {
        var character = repository.GetCharacter(session.AccountId, session.CharacterId);
        if (character is null || _gear is null)
            return BuildTaskRefusal(sequence, GearTask);
        byte[] packet;
        try
        {
            // testing.progression retail: the owned gear (Scenario.RetailWardrobe), as the House Wardrobe lists it.
            if (TailorGearStore.Active(repository))
                packet = GearCrafts.Patch(GearCloset.OwnedView(sequence, character, repository), repository, character);
            else if (Legacy.Server.Configuration.ProgressionRules.Retail) packet = Legacy.Server.Game.Scenario.RetailWardrobe.Roster(sequence, character, repository, _gear).Packet; else
            if (GearCrafts.InTown) packet = GearCrafts.Patch(GearCloset.ViewOf(sequence, character) ?? WardrobeWireCodec.BuildRoster(sequence, character, _gear).Packet, repository, character); else
            packet = GearCloset.ViewOf(sequence, character) ?? WardrobeWireCodec.BuildRoster(sequence, character, _gear).Packet;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or InvalidDataException or IOException or UnauthorizedAccessException or TimeoutException)
        {
            ConsoleLog.Warning($"Game[{session.ConnectionId}] Main Commands: Gear not built: {exception.Message}");
            return BuildTaskRefusal(sequence, GearTask);
        }
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(10), GearTask);
        ConsoleLog.Info($"Game[{session.ConnectionId}] Main Commands: Gear roster.");
        return packet;
    }

    public static byte[] BuildTaskRefusal(int sequence, ushort task)
    {
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, GameOpcode.SceneTaskData);
        writer.WriteInt32(sequence);
        writer.WriteInt32(UnableToProcess);
        writer.WriteUInt16(task);
        return writer.ToArray();
    }
}
