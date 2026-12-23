using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Battle;
using Legacy.Server.Domain;
using Legacy.Server.Diagnostics;
using Legacy.Server.Persistence;
using Legacy.Server.World;

namespace Legacy.Server.Game.Scenario;

/// <summary>
/// Battle Preparations in the QUEST room 0x0003021A of 573, 574, 545 and 546 under testing.progression retail: the three lists the panel
/// asks for and the 080C of its Confirm.
/// </summary>
internal static class QuestRoomPreparation
{
    /// <summary>The panel state of one QUEST room of a connection: the last weapon page's tokens and the confirmed choice.</summary>
    private sealed class Choice(int character, int handle)
    {
        private IReadOnlyDictionary<byte, ArenaRoomRegistry.IssuedWeapon> _issued = new Dictionary<byte, ArenaRoomRegistry.IssuedWeapon>();
        private ArenaRoomRegistry.SeatPick? _pick;

        public int Character { get; } = character;

        public int Handle { get; } = handle;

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

    private static readonly ConditionalWeakTable<GameSessionContext, Choice> Choices = new();

    /// <summary>Byte 113 of the room's configuration.</summary>
    internal static Func<byte> EquippedItems { get; set; } =
        () => FirstBattleWireCodec.CopyClientConfiguration()[ArenaWireCodec.EquippedItemsOffset];

    /// <summary>The weapon and items the connection's current QUEST room confirmed (080C), or false when none was.</summary>
    public static bool TryGetChoice(GameSessionContext session, out ArenaRoomRegistry.SeatPick pick)
    {
        ArgumentNullException.ThrowIfNull(session);
        pick = null!;
        if (!Choices.TryGetValue(session, out var choice) || choice.Character != session.FirstBattle.CharacterId ||
            choice.Handle != session.FirstBattle.Handle || choice.Pick is not { } confirmed)
            return false;
        pick = confirmed;
        return true;
    }

    public static bool TryProcess(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, ClientWeaponCatalog weapons, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (packet.Length < 6 || session.AccountId <= 0 || session.CharacterId <= 0)
            return false;
        var opcode = (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(packet);
        ushort task = 0;
        if (opcode == GameOpcode.SceneTaskData)
        {
            if (packet.Length != ArenaWireCodec.RequestEnvelopeLength || packet[8] != ArenaWireCodec.PreparationMode ||
                BinaryPrimitives.ReadInt32BigEndian(packet[9..]) != 0)
                return false;
            task = BinaryPrimitives.ReadUInt16BigEndian(packet[6..]);
            if (task is not (ArenaWireCodec.LieutenantsTask or CityMainCommands.WeaponsTask or ArenaWireCodec.PreparationItemsTask))
                return false;
        }
        else if (opcode != GameOpcode.QuestRoomPreparation)
            return false;
        var room = session.FirstBattle;
        if (session.CurrentSceneKey != FirstBattleWireCodec.PreparationSceneKey || session.PendingSceneKey != 0 ||
            room.CharacterId != session.CharacterId || room.Handle <= 0)
            return false;
        var phase = room.Phase;
        var choosing = phase is FirstBattlePhase.PreparationDescribed or FirstBattlePhase.LoadoutDescribed;
        var launching = phase is FirstBattlePhase.Ready or FirstBattlePhase.LaunchScheduled;
        if (!choosing && !launching)
            return false;
        // After the room's Confirm the button is grey: task 7 and task 4 go on.
        if (launching && opcode == GameOpcode.SceneTaskData && task != ArenaWireCodec.PreparationItemsTask)
            return false;
        if (CampaignRoomProtocol.TryGet(session, out _) ||
            ArenaRoomRegistry.TryFind(session, out var arena, out _) && ReferenceEquals(arena.World, world))
            return false;
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        var handle = room.Handle;
        if (opcode == GameOpcode.QuestRoomPreparation)
        {
            result = GameProtocolResult.One(Choose(session, packet, sequence, repository, weapons, handle, choosing));
            return true;
        }
        if (launching)
        {
            ConsoleLog.Info($"Game[{session.ConnectionId}] QUEST room {handle} Battle Preparations items refused: room is {phase}.");
            result = GameProtocolResult.One(CityMainCommands.BuildTaskRefusal(sequence, task));
            return true;
        }
        switch (task)
        {
            case ArenaWireCodec.LieutenantsTask:
                ConsoleLog.Info($"Game[{session.ConnectionId}] QUEST room {handle} Battle Preparations opened: no lieutenants.");
                result = GameProtocolResult.One(ArenaWireCodec.BuildPreparationLieutenants(sequence));
                return true;
            case ArenaWireCodec.PreparationItemsTask:
            {
                var held = HeldItems(session, repository);
                ConsoleLog.Info($"Game[{session.ConnectionId}] QUEST room {handle} Battle Preparations items: " +
                    (held.Count == 0 ? "none held." : string.Join(", ", held.Select(item => $"{item.ItemId} x{item.Quantity}")) + "."));
                result = GameProtocolResult.One(CityMainCommands.BuildShelf(sequence, task, ArenaWireCodec.PreparationItemSlots, held));
                return true;
            }
            default:
                result = GameProtocolResult.One(WeaponPage(session, sequence, repository, weapons, handle));
                return true;
        }
    }

    /// <summary>The choice state of the connection's current room; a room with another character or handle starts empty.</summary>
    private static Choice Current(GameSessionContext session)
    {
        var character = session.FirstBattle.CharacterId;
        var handle = session.FirstBattle.Handle;
        if (Choices.TryGetValue(session, out var choice) && choice.Character == character && choice.Handle == handle)
            return choice;
        choice = new Choice(character, handle);
        Choices.AddOrUpdate(session, choice);
        return choice;
    }

    /// <summary>The held Special and Support items (no gems 1..5, no empty stacks, none hidden), lowest id first, at most 110.</summary>
    private static IReadOnlyList<ItemStack> HeldItems(GameSessionContext session, IGameRepository repository)
    {
        var economy = (repository as ICharacterEconomyRepository)?.GetEconomy(session.AccountId, session.CharacterId);
        if (economy is null)
            return [];
        return economy.Items
            .Where(item => item.Quantity > 0 && (CityMainCommands.IsOnShelf(CityMainCommands.SpecialShelf, item.ItemId) ||
                CityMainCommands.IsOnShelf(CityMainCommands.SupportShelf, item.ItemId)))
            .Where(item => !PreparationHiddenItems.Hides(item.ItemId))
            // testing.progression retail: Herbal Tea (69, the TNG quests' S reward) is not offered: its effect in a quest battle is handled
            // apart (CourtyardQuests.cs).
            .Where(item => !(Configuration.ProgressionRules.Retail && item.ItemId == CourtyardQuests.HerbalTea))
            .OrderBy(item => item.ItemId).Take(ArenaWireCodec.PreparationItemSlots).ToArray();
    }

    private static byte[] WeaponPage(GameSessionContext session, int sequence, IGameRepository repository, ClientWeaponCatalog weapons,
        int handle)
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
            var capacity = ArmorySlots.Active ? ArmorySlots.Capacity : ClientWeaponCatalog.ArmoryStorageCapacity;
            foreach (var instance in character.Weapons.OrderBy(item => item.Id == character.EquippedWeaponInstanceId ? 0 : 1)
                         .ThenBy(item => item.Id))
            {
                if (entries.Count == capacity)
                    skipped.Add($"{instance.CatalogId} (copy {instance.Id}): over {capacity}");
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
        packet[12] = ArenaWireCodec.PreparationMode;
        var page = new Dictionary<byte, ArenaRoomRegistry.IssuedWeapon>(roster.WeaponInstanceIdsByToken.Count);
        foreach (var (token, instanceId) in roster.WeaponInstanceIdsByToken)
            page[token] = new ArenaRoomRegistry.IssuedWeapon(instanceId,
                entries.First(entry => entry.Instance.Id == instanceId).Instance.CatalogId);
        Current(session).Issued = page;
        ConsoleLog.Info($"Game[{session.ConnectionId}] QUEST room {handle} Battle Preparations weapons: " +
            string.Join(", ", page.OrderBy(row => row.Key).Select(row => $"token {row.Key} = {row.Value.CatalogId} (copy {row.Value.InstanceId})")) +
            (page.Count == 0 ? "none" : "") + (skipped.Count == 0 ? "." : $"; not listed: {string.Join("; ", skipped)}."));
        return packet;
    }

    /// <summary>
    /// 080C: every field is checked before the room's choice changes; any failure is the refusal (result −1, the handle the request names),
    /// which leaves the client's room model as it was.
    /// </summary>
    private static byte[] Choose(GameSessionContext session, ReadOnlySpan<byte> packet, int sequence, IGameRepository repository,
        ClientWeaponCatalog weapons, int handle, bool choosing)
    {
        var named = packet.Length >= 10 ? BinaryPrimitives.ReadInt32BigEndian(packet[6..]) : handle;
        var pick = ReadPick(session, packet, named, handle, choosing, repository, weapons, out var character, out var detail, out var reason);
        if (pick is null || character is null)
        {
            ConsoleLog.Info($"Game[{session.ConnectionId}] QUEST room {handle} 080C {detail}: refused, {reason}.");
            return ArenaWireCodec.BuildPreparationRefusal(sequence, named);
        }
        var choice = Current(session);
        var unchanged = choice.Pick == pick;
        choice.Pick = pick;
        ConsoleLog.Info($"Game[{session.ConnectionId}] QUEST room {handle} 080C {detail}: " +
            (unchanged ? "unchanged" : "the room now carries it") + "; nothing is saved.");
        var reply = FirstBattleLobbyCodec.BuildLoadout(sequence, handle, character);
        BinaryPrimitives.WriteUInt16BigEndian(reply, (ushort)GameOpcode.QuestRoomPreparation);
        var row = reply.AsSpan(LoadoutRowInPacket);
        if (pick.HasWeapon)
            BinaryPrimitives.WriteUInt16BigEndian(row[ArenaWireCodec.RowWeaponOffset..], pick.WeaponCatalogId);
        BinaryPrimitives.WriteUInt16BigEndian(row[ArenaWireCodec.RowSpecialItemOffset..], pick.SpecialItemId);
        BinaryPrimitives.WriteUInt16BigEndian(row[ArenaWireCodec.RowSupportItemOffset..], pick.SupportItemId);
        row[ArenaWireCodec.RowLieutenantOffset] = 0;
        return reply;
    }

    /// <summary>
    /// The own row in 080F / 080C: opcode, sequence, result, handle, u16 length (16 bytes), then the block's 54 header bytes.
    /// </summary>
    private const int LoadoutRowInPacket = 16 + ArenaWireCodec.LoadoutRowsOffset;

    /// <summary>The choice an 080C asks for, or null with the reason the room may not have it.</summary>
    private static ArenaRoomRegistry.SeatPick? ReadPick(GameSessionContext session, ReadOnlySpan<byte> packet, int named, int handle,
        bool choosing, IGameRepository repository, ClientWeaponCatalog weapons, out Character? character, out string detail, out string reason)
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
            : named != handle ? $"handle 0x{named:X8}"
            : tokenAgain != token ? $"second token {tokenAgain}"
            : dish != 0 || dishSlot != 0 ? "no Dining Effect is kept"
            : lieutenant is not (0 or ArenaWireCodec.NoLieutenant) ? "no lieutenant is offered in a QUEST room"
            : !choosing ? $"room is {session.FirstBattle.Phase}"
            : "";
        if (reason.Length > 0)
            return null;
        character = repository.GetCharacter(session.AccountId, session.CharacterId);
        if (character is null)
        {
            reason = "no character";
            return null;
        }
        var choice = Current(session);
        var current = choice.Pick ?? ArenaRoomRegistry.SeatPick.None;
        int instanceId;
        ushort catalogId;
        if (token == 0)
        {
            var shown = current.HasWeapon ? current.WeaponCatalogId : character.WeaponId;
            if (weapon != shown && weapon != 0)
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
        reason = ItemRefusal(session, repository, special, support);
        return reason.Length > 0 ? null : new ArenaRoomRegistry.SeatPick(instanceId, catalogId, special, support);
    }

    /// <summary>Items must be held, of their button's kind, not hidden, and a special item needs the room's Equipped Items On.</summary>
    private static string ItemRefusal(GameSessionContext session, IGameRepository repository, ushort special, ushort support)
    {
        if (special == 0 && support == 0)
            return "";
        // testing.progression retail: Herbal Tea (69) is never on this panel's task 6 shelf, the only list its items come from.
        if (Configuration.ProgressionRules.Retail && (special == CourtyardQuests.HerbalTea || support == CourtyardQuests.HerbalTea)) return $"item {CourtyardQuests.HerbalTea} (Herbal Tea) is not offered in a QUEST room";
        var economy = (repository as ICharacterEconomyRepository)?.GetEconomy(session.AccountId, session.CharacterId);
        bool Held(ushort id) => economy is not null && economy.Items.Any(item => item.ItemId == id && item.Quantity > 0);
        return special != 0 && EquippedItems() != 0 ? "Equipped Items is Off in this room"
            : special != 0 && !CityMainCommands.IsOnShelf(CityMainCommands.SpecialShelf, special) ? $"item {special} is not a special item"
            : special != 0 && PreparationHiddenItems.Hides(special) ? $"special item {special} is hidden in this test period"
            : special != 0 && !Held(special) ? $"special item {special} is not held"
            : support != 0 && !CityMainCommands.IsOnShelf(CityMainCommands.SupportShelf, support) ? $"item {support} is not a support item"
            : support != 0 && PreparationHiddenItems.Hides(support) ? $"support item {support} is hidden in this test period"
            : support != 0 && !Held(support) ? $"support item {support} is not held"
            : "";
    }
}
