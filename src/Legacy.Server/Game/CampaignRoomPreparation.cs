using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Battle;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;
using Legacy.Server.World;

namespace Legacy.Server.Game;

public static class CampaignRoomPreparation
{
    /// <summary>The panel state of one room: the last weapon page's tokens and the confirmed choice.</summary>
    private sealed class Choice
    {
        private IReadOnlyDictionary<byte, ArenaRoomRegistry.IssuedWeapon> _issued = new Dictionary<byte, ArenaRoomRegistry.IssuedWeapon>();
        private ArenaRoomRegistry.SeatPick? _pick;

        public IReadOnlyDictionary<byte, ArenaRoomRegistry.IssuedWeapon> Issued
        {
            get => Volatile.Read(ref _issued);
            set => Volatile.Write(ref _issued, value);
        }

        public ArenaRoomRegistry.SeatPick? Pick
        {
            get => Volatile.Read(ref _pick);
            set => Volatile.Write(ref _pick, value);
        }
    }

    private static readonly ConditionalWeakTable<CampaignRoomProtocol.Room, Choice> Choices = new();
    private static CampaignPreparationTestingRule _rule = CampaignPreparationTestingRule.Off;

    /// <summary>The rule the process runs with (testing.campaignPreparation, set once at start).</summary>
    public static CampaignPreparationTestingRule Rule => _rule;

    /// <summary>Sets the rule; a value outside the enum is refused and the rule stays.</summary>
    public static void Use(CampaignPreparationTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.campaignPreparation must be off, panel or carry; the configuration gives {rule:D}.");
        _rule = rule;
    }

    /// <summary>The start line of the rule.</summary>
    public static string StartLine(CampaignPreparationTestingRule rule) =>
        $"Campaign preparation: {rule} (" + (rule == CampaignPreparationTestingRule.Off
            ? "Battle Preparations in a Campaign room: task 7 gets 0xFFFF1514 and the room's buttons stay off after the panel, " +
              "task 6 no answer, every 080C -1"
            : "Battle Preparations in a Campaign room: task 7 the empty lieutenant list, so the panel's end turns the room's " +
              "buttons back on; task 4 mode 4 the character's own weapons with their tokens kept for the room; task 6 mode 4 the " +
              "110 held special and support slots; 080C checked and answered with the room's team block or -1; nothing is saved" +
              (rule == CampaignPreparationTestingRule.Carry
                  ? "; carry: the room keeps the choice for the battle (TryGetChoice), the launch does not read it and the " +
                    "battle starts with the saved weapon"
                  : "")) + ").";

    /// <summary>The weapon and items the room's panel confirmed (080C), or false when none was confirmed.</summary>
    public static bool TryGetChoice(CampaignRoomProtocol.Room room, out ArenaRoomRegistry.SeatPick pick)
    {
        ArgumentNullException.ThrowIfNull(room);
        pick = null!;
        if (!Choices.TryGetValue(room, out var choice) || choice.Pick is not { } confirmed)
            return false;
        pick = confirmed;
        return true;
    }

    /// <summary>
    /// 0A0B task 7, 4 or 6 with mode 4 and target 0, and every 080C, of a connection in its own described Campaign room with no Arena room;
    /// false for everything else and under <see cref="CampaignPreparationTestingRule.Off"/>.
    /// </summary>
    public static bool TryProcess(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, ClientWeaponCatalog weapons, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (_rule == CampaignPreparationTestingRule.Off || packet.Length < 6)
            return false;
        var opcode = (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(packet);
        if (opcode is not (GameOpcode.SceneTaskData or GameOpcode.QuestRoomPreparation) || !TryRoom(session, world, out var room))
            return false;
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        if (opcode == GameOpcode.QuestRoomPreparation)
        {
            result = GameProtocolResult.One(Choose(session, packet, sequence, repository, weapons, room));
            return true;
        }
        return TryList(session, packet, sequence, repository, weapons, room, out result);
    }

    /// <summary>
    /// The connection's own Campaign room, found as <see cref="CampaignRoomProtocol.TryProcess"/> finds it, while no Arena room in the same
    /// world holds the connection (the Arena handles its own room first).
    /// </summary>
    private static bool TryRoom(GameSessionContext session, WorldSnapshot world, out CampaignRoomProtocol.Room room)
    {
        room = null!;
        if (session.AccountId <= 0 || session.CharacterId <= 0 || session.CurrentSceneKey != CampaignRoomProtocol.RoomSceneKey ||
            session.PendingSceneKey != 0 || !CampaignRoomProtocol.TryGet(session, out room) || !ReferenceEquals(room.World, world) ||
            room.Account != session.AccountId || room.Character != session.CharacterId || room.Phase == CampaignRoomProtocol.Phase.Created)
            return false;
        return !(ArenaRoomRegistry.TryFind(session, out var arena, out _) && ReferenceEquals(arena.World, world));
    }

    /// <summary>The panel's lists.</summary>
    private static bool TryList(GameSessionContext session, ReadOnlySpan<byte> packet, int sequence, IGameRepository repository,
        ClientWeaponCatalog weapons, CampaignRoomProtocol.Room room, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (packet.Length != ArenaWireCodec.RequestEnvelopeLength || packet[8] != ArenaWireCodec.PreparationMode ||
            BinaryPrimitives.ReadInt32BigEndian(packet[9..]) != 0)
            return false;
        var task = BinaryPrimitives.ReadUInt16BigEndian(packet[6..]);
        if (task is not (ArenaWireCodec.LieutenantsTask or ArenaWireCodec.PreparationItemsTask or CityMainCommands.WeaponsTask))
            return false;
        if (room.Phase != CampaignRoomProtocol.Phase.Described)
        {
            if (task != ArenaWireCodec.PreparationItemsTask)
                return false;
            ConsoleLog.Info($"Game[{session.ConnectionId}] Campaign room {room.Handle} Battle Preparations items refused: room is {room.Phase}.");
            result = GameProtocolResult.One(CityMainCommands.BuildTaskRefusal(sequence, task));
            return true;
        }
        switch (task)
        {
            case ArenaWireCodec.LieutenantsTask:
                ConsoleLog.Info($"Game[{session.ConnectionId}] Campaign room {room.Handle} Battle Preparations opened: no lieutenants.");
                result = GameProtocolResult.One(ArenaWireCodec.BuildPreparationLieutenants(sequence));
                return true;
            case ArenaWireCodec.PreparationItemsTask:
            {
                var held = HeldItems(session, repository);
                ConsoleLog.Info($"Game[{session.ConnectionId}] Campaign room {room.Handle} Battle Preparations items: " +
                    (held.Count == 0 ? "none held." : string.Join(", ", held.Select(item => $"{item.ItemId} x{item.Quantity}")) + "."));
                result = GameProtocolResult.One(CityMainCommands.BuildShelf(sequence, task, ArenaWireCodec.PreparationItemSlots, held));
                return true;
            }
            default:
                result = GameProtocolResult.One(WeaponPage(session, sequence, repository, weapons, room));
                return true;
        }
    }

    /// <summary>The held Special and Support items (no gems 1..5, no empty stacks), lowest id first, at most 110.</summary>
    private static IReadOnlyList<ItemStack> HeldItems(GameSessionContext session, IGameRepository repository)
    {
        var economy = (repository as ICharacterEconomyRepository)?.GetEconomy(session.AccountId, session.CharacterId);
        if (economy is null)
            return [];
        return economy.Items
            .Where(item => item.Quantity > 0 && (CityMainCommands.IsOnShelf(CityMainCommands.SpecialShelf, item.ItemId) ||
                CityMainCommands.IsOnShelf(CityMainCommands.SupportShelf, item.ItemId)))
            .Where(item => !PreparationHiddenItems.Hides(item.ItemId))
            .OrderBy(item => item.ItemId).Take(ArenaWireCodec.PreparationItemSlots).ToArray();
    }

    /// <summary>
    /// Task 4 mode 4: the character's own released player weapons, the equipped copy first, in the record form of Main Commands' Weapons.
    /// </summary>
    private static byte[] WeaponPage(GameSessionContext session, int sequence, IGameRepository repository, ClientWeaponCatalog weapons,
        CampaignRoomProtocol.Room room)
    {
        var character = repository.GetCharacter(session.AccountId, session.CharacterId);
        var entries = new List<ArmoryRosterEntry>();
        var skipped = new List<string>();
        if (character is null || weapons.IsEmpty)
        {
            skipped.Add(character is null ? "no character" : "no weapon catalog");
        }
        else
        {
            foreach (var instance in character.Weapons.OrderBy(item => item.Id == character.EquippedWeaponInstanceId ? 0 : 1)
                         .ThenBy(item => item.Id))
            {
                if (ArmorySlots.Active) { if (entries.Count == ArmorySlots.Capacity) skipped.Add($"{instance.CatalogId} (copy {instance.Id}): over {ArmorySlots.Capacity}"); else if (!ParticipantLoadout.IsPlayerWeapon(instance.CatalogId) || !weapons.TryGetReleased(instance.CatalogId, out var slotDefinition)) skipped.Add($"{instance.CatalogId} (copy {instance.Id}): not a released player weapon"); else entries.Add(new ArmoryRosterEntry(WeaponUsageRule.Project(WeaponUpgradeValues.Project(instance)), slotDefinition)); } else
                if (entries.Count == ClientWeaponCatalog.ArmoryStorageCapacity)
                    skipped.Add($"{instance.CatalogId} (copy {instance.Id}): over {ClientWeaponCatalog.ArmoryStorageCapacity}");
                else if (!ParticipantLoadout.IsPlayerWeapon(instance.CatalogId) || !weapons.TryGetReleased(instance.CatalogId, out var definition))
                    skipped.Add($"{instance.CatalogId} (copy {instance.Id}): not a released player weapon");
                else
                    entries.Add(new ArmoryRosterEntry(WeaponUsageRule.Project(WeaponUpgradeValues.Project(instance)), definition));
            }
        }
        ArmoryRoster roster;
        try
        {
            roster = ArmoryWireCodec.BuildRoster(sequence, entries);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            skipped.Add($"page not built ({exception.Message}), sent empty");
            entries.Clear();
            roster = ArmoryWireCodec.BuildRoster(sequence, entries);
        }
        var packet = roster.Packet;
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(10), CityMainCommands.WeaponsTask);
        packet[12] = character is not null && TestingArsenal.Current.Applies(character) && !weapons.IsEmpty
            ? WeaponArsenal.Status
            : ArenaWireCodec.PreparationMode;
        var page = new Dictionary<byte, ArenaRoomRegistry.IssuedWeapon>(roster.WeaponInstanceIdsByToken.Count);
        foreach (var (token, instanceId) in roster.WeaponInstanceIdsByToken)
            page[token] = new ArenaRoomRegistry.IssuedWeapon(instanceId,
                entries.First(entry => entry.Instance.Id == instanceId).Instance.CatalogId);
        Choices.GetValue(room, _ => new Choice()).Issued = page;
        ConsoleLog.Info($"Game[{session.ConnectionId}] Campaign room {room.Handle} Battle Preparations weapons: " +
            string.Join(", ", page.OrderBy(row => row.Key).Select(row => $"token {row.Key} = {row.Value.CatalogId} (copy {row.Value.InstanceId})")) +
            (page.Count == 0 ? "none" : "") + $"; Status {packet[12]}" +
            (skipped.Count == 0 ? "." : $"; not listed: {string.Join("; ", skipped)}."));
        return packet;
    }

    /// <summary>
    /// 080C: every field is checked before the room's choice changes; any failure is the refusal (result −1, the handle), which leaves the
    /// client's room model as it was.
    /// </summary>
    private static byte[] Choose(GameSessionContext session, ReadOnlySpan<byte> packet, int sequence, IGameRepository repository,
        ClientWeaponCatalog weapons, CampaignRoomProtocol.Room room)
    {
        var handle = packet.Length >= 10 ? BinaryPrimitives.ReadInt32BigEndian(packet[6..]) : room.Handle;
        var pick = ReadPick(session, packet, handle, repository, weapons, room, out var character, out var detail, out var reason);
        if (pick is null || character is null)
        {
            ConsoleLog.Info($"Game[{session.ConnectionId}] Campaign room {room.Handle} 080C {detail}: refused, {reason}.");
            return ArenaWireCodec.BuildPreparationRefusal(sequence, handle);
        }
        var choice = Choices.GetValue(room, _ => new Choice());
        var unchanged = choice.Pick == pick;
        choice.Pick = pick;
        ConsoleLog.Info($"Game[{session.ConnectionId}] Campaign room {room.Handle} 080C {detail}: " +
            (unchanged ? "unchanged" : "the room now carries it") + "; nothing is saved.");
        return ArenaWireCodec.BuildTeamLoadout(GameOpcode.QuestRoomPreparation, sequence, room.Handle,
            [new ArenaWireCodec.RoomPlayer(0, 0, character, false, true, GameWireCodec.PlayerEntityId) { Pick = pick }]);
    }

    /// <summary>The choice an 080C asks for, or null with the reason the room may not have it.</summary>
    private static ArenaRoomRegistry.SeatPick? ReadPick(GameSessionContext session, ReadOnlySpan<byte> packet, int handle,
        IGameRepository repository, ClientWeaponCatalog weapons, CampaignRoomProtocol.Room room, out Character? character,
        out string detail, out string reason)
    {
        character = null;
        detail = $"({packet.Length} bytes)";
        if (packet.Length != ArenaWireCodec.PreparationRequestLength)
        {
            reason = $"not {ArenaWireCodec.PreparationRequestLength} bytes";
            return null;
        }
        var token = packet[10];
        var fields = BinaryPrimitives.ReadUInt16BigEndian(packet[11..]);
        var weapon = BinaryPrimitives.ReadUInt16BigEndian(packet[13..]);
        var special = BinaryPrimitives.ReadUInt16BigEndian(packet[15..]);
        var support = BinaryPrimitives.ReadUInt16BigEndian(packet[17..]);
        var dish = BinaryPrimitives.ReadUInt16BigEndian(packet[19..]);
        var dishSlot = packet[21];
        var tokenAgain = packet[22];
        var lieutenant = packet[23];
        detail = $"token {token} weapon {weapon} special {special} support {support} dish {dish}/{dishSlot} lieutenant {lieutenant}";
        reason = fields != ArenaWireCodec.PreparationFieldsLength ? $"field length {fields}"
            : handle != room.Handle ? $"handle 0x{handle:X8}"
            : tokenAgain != token ? $"second token {tokenAgain}"
            : dish != 0 || dishSlot != 0 ? "no Dining Effect is kept"
            : lieutenant is not (0 or ArenaWireCodec.NoLieutenant) ? "no lieutenant is offered in a Campaign room"
            : room.Phase != CampaignRoomProtocol.Phase.Described ? $"room is {room.Phase}"
            : "";
        if (reason.Length > 0)
            return null;
        character = repository.GetCharacter(session.AccountId, session.CharacterId);
        if (character is null)
        {
            reason = "no character";
            return null;
        }
        var choice = Choices.GetValue(room, _ => new Choice());
        var current = choice.Pick ?? ArenaRoomRegistry.SeatPick.None;
        int instanceId;
        ushort catalogId;
        if (token == 0)
        {
            var shown = current.HasWeapon ? current.WeaponCatalogId : character.WeaponId;
            if (weapon != shown)
            {
                reason = $"no token, and weapon {weapon} is not the room's {shown}";
                return null;
            }
            (instanceId, catalogId) = (current.WeaponInstanceId, current.WeaponCatalogId);
        }
        else
        {
            var owner = character;
            reason = !choice.Issued.TryGetValue(token, out var issued) ? "the token is not on the last weapon page"
                : issued.CatalogId != weapon ? $"token {token} is weapon {issued.CatalogId}"
                : !ParticipantLoadout.IsPlayerWeapon(weapon) || !weapons.TryGet(weapon, out _) ? "not a player weapon"
                : !owner.Weapons.Any(item => item.Id == issued.InstanceId && item.CatalogId == weapon) ? "the copy is no longer owned"
                : "";
            if (reason.Length > 0)
                return null;
            (instanceId, catalogId) = (issued.InstanceId, weapon);
        }
        reason = ItemRefusal(session, repository, room, special, support);
        return reason.Length > 0 ? null : new ArenaRoomRegistry.SeatPick(instanceId, catalogId, special, support);
    }

    /// <summary>Items must be held, of their button's kind, and a special item needs the room's Equipped Items On.</summary>
    private static string ItemRefusal(GameSessionContext session, IGameRepository repository, CampaignRoomProtocol.Room room,
        ushort special, ushort support)
    {
        if (special == 0 && support == 0)
            return "";
        var economy = (repository as ICharacterEconomyRepository)?.GetEconomy(session.AccountId, session.CharacterId);
        bool Held(ushort id) => economy is not null && economy.Items.Any(item => item.ItemId == id && item.Quantity > 0);
        return special != 0 && room.Configuration[ArenaWireCodec.EquippedItemsOffset] != 0 ? "Equipped Items is Off in this room"
            : special != 0 && !CityMainCommands.IsOnShelf(CityMainCommands.SpecialShelf, special) ? $"item {special} is not a special item"
            : special != 0 && PreparationHiddenItems.Hides(special) ? $"special item {special} is hidden in this test period"
            : special != 0 && !Held(special) ? $"special item {special} is not held"
            : support != 0 && !CityMainCommands.IsOnShelf(CityMainCommands.SupportShelf, support) ? $"item {support} is not a support item"
            : support != 0 && PreparationHiddenItems.Hides(support) ? $"support item {support} is hidden in this test period"
            : support != 0 && !Held(support) ? $"support item {support} is not held"
            : "";
    }
}
