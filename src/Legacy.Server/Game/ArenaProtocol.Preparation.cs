using System.Buffers.Binary;
using Legacy.Server.Battle;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game;

/// <summary>
/// Battle Preparations in a PvP room (<see cref="ArenaWireCodec.BuildTeamLoadout"/> has the client side): the three lists the panel asks
/// for and the 080C of Confirm.
/// </summary>
public static partial class ArenaProtocol
{
    /// <summary>0A0B task 7, 6 or 4 with mode 4 and target 0 from a member who may still choose, and every 080C of the room.</summary>
    private static bool TryPreparation(GameSessionContext session, ReadOnlySpan<byte> packet, GameOpcode opcode, int sequence,
        IGameRepository repository, ArenaRoomRegistry.Room room, ArenaRoomRegistry.Member member,
        out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (opcode == GameOpcode.QuestRoomPreparation)
        {
            result = GameProtocolResult.One(Prepare(session, packet, sequence, repository, room, member));
            return true;
        }
        if (opcode != GameOpcode.SceneTaskData || packet.Length != ArenaWireCodec.RequestEnvelopeLength ||
            packet[8] != ArenaWireCodec.PreparationMode || BinaryPrimitives.ReadInt32BigEndian(packet[9..]) != 0)
            return false;
        var task = BinaryPrimitives.ReadUInt16BigEndian(packet[6..]);
        if (task is not (ArenaWireCodec.LieutenantsTask or ArenaWireCodec.PreparationItemsTask or CityMainCommands.WeaponsTask))
            return false;
        if (!MayChoose(room, member, out var reason))
        {
            if (task != ArenaWireCodec.PreparationItemsTask)
                return false;
            ConsoleLog.Info($"Game[{session.ConnectionId}] room 0x{room.Id:X8} Battle Preparations items refused: {reason}.");
            result = GameProtocolResult.One(CityMainCommands.BuildTaskRefusal(sequence, task));
            return true;
        }
        switch (task)
        {
            case ArenaWireCodec.LieutenantsTask:
                if (LieutenantCatalog.TryPage(session, sequence, room, SeatWeapon(session, repository, member), out var lieutenants))
                {
                    result = GameProtocolResult.One(lieutenants);
                    return true;
                }
                ConsoleLog.Info($"Game[{session.ConnectionId}] room 0x{room.Id:X8} Battle Preparations opened: no lieutenants.");
                result = GameProtocolResult.One(ArenaWireCodec.BuildPreparationLieutenants(sequence));
                return true;
            case ArenaWireCodec.PreparationItemsTask:
            {
                if (PreparationItemLoans.TryPage(session, room, member, sequence, out var lent, repository))
                {
                    result = GameProtocolResult.One(lent);
                    return true;
                }
                var held = PreparationItems(session, repository);
                ConsoleLog.Info($"Game[{session.ConnectionId}] room 0x{room.Id:X8} Battle Preparations items: " +
                    (held.Count == 0 ? "none held." : string.Join(", ", held.Select(item => $"{item.ItemId} x{item.Quantity}")) + "."));
                result = GameProtocolResult.One(CityMainCommands.BuildShelf(sequence, task, ArenaWireCodec.PreparationItemSlots, held));
                return true;
            }
            default:
                return TryWeaponPage(session, sequence, repository, room, member, out result);
        }
    }

    /// <summary>The seat's weapon for the lieutenant list: the confirmed pick, else the saved weapon.</summary>
    private static ushort SeatWeapon(GameSessionContext session, IGameRepository repository, ArenaRoomRegistry.Member member) =>
        member.Pick is { HasWeapon: true } pick ? pick.WeaponCatalogId
            : repository.GetCharacter(session.AccountId, session.CharacterId)?.WeaponId ?? LieutenantCatalog.GenericWeapon;

    /// <summary>A member may choose while the room is open, it is in the room scene and it is not ready.</summary>
    private static bool MayChoose(ArenaRoomRegistry.Room room, ArenaRoomRegistry.Member member, out string reason)
    {
        reason = room.Phase != ArenaRoomRegistry.RoomPhase.Open ? $"room is {room.Phase}"
            : member.Phase != ArenaRoomRegistry.MemberPhase.Described ? $"member is {member.Phase}"
            : member.Ready ? "member is ready"
            : "";
        return reason.Length == 0;
    }

    /// <summary>The held Special and Support items (no gems 1..5, no empty stacks), lowest id first, at most 110.</summary>
    private static IReadOnlyList<ItemStack> PreparationItems(GameSessionContext session, IGameRepository repository)
    {
        var economy = (repository as ICharacterEconomyRepository)?.GetEconomy(session.AccountId, session.CharacterId);
        if (economy is null)
            return [];
        return economy.Items
            .Where(item => item.Quantity > 0 && (IsHeldKind(item.ItemId, CityMainCommands.SpecialShelf) ||
                IsHeldKind(item.ItemId, CityMainCommands.SupportShelf)))
            .Where(item => !PreparationHiddenItems.Hides(item.ItemId))
            .OrderBy(item => item.ItemId).Take(ArenaWireCodec.PreparationItemSlots).ToArray();
    }

    private static bool IsHeldKind(ushort itemId, ushort shelf) => CityMainCommands.IsOnShelf(shelf, itemId);

    /// <summary>
    /// Task 4 mode 4: the character's own weapons in the Armory record form, the equipped copy first; the tokens are kept on the member so
    /// that 080C names the exact copy.
    /// </summary>
    private static bool TryWeaponPage(GameSessionContext session, int sequence, IGameRepository repository,
        ArenaRoomRegistry.Room room, ArenaRoomRegistry.Member member, out GameProtocolResult result)
    {
        var character = repository.GetCharacter(session.AccountId, session.CharacterId);
        var entries = new List<ArmoryRosterEntry>();
        var skipped = new List<string>();
        if (character is null || _weaponCatalog is not { IsEmpty: false } weapons)
        {
            skipped.Add(character is null ? "no character" : "no weapon catalog");
            result = GameProtocolResult.One(WeaponPage(session, sequence, room, member, entries, skipped));
            return true;
        }
        if (!_weaponLoans.IsOff)
        {
            result = GameProtocolResult.One(LoanPage(session, sequence, room, member, character, weapons));
            return true;
        }
        foreach (var instance in character.Weapons.OrderBy(item => item.Id == character.EquippedWeaponInstanceId ? 0 : 1)
                     .ThenBy(item => item.Id))
        {
            if (ArmorySlots.Active) { if (entries.Count == ArmorySlots.Capacity) skipped.Add($"{instance.CatalogId} (copy {instance.Id}): over {ArmorySlots.Capacity}"); else if (!ParticipantLoadout.IsPlayerWeapon(instance.CatalogId) || !weapons.TryGetReleased(instance.CatalogId, out var slotDefinition)) skipped.Add($"{instance.CatalogId} (copy {instance.Id}): not a released player weapon"); else entries.Add(new ArmoryRosterEntry(WeaponUsageRule.Project(instance), slotDefinition)); } else
            if (entries.Count == ClientWeaponCatalog.ArmoryStorageCapacity)
                skipped.Add($"{instance.CatalogId} (copy {instance.Id}): over {ClientWeaponCatalog.ArmoryStorageCapacity}");
            else if (!ParticipantLoadout.IsPlayerWeapon(instance.CatalogId) || !weapons.TryGetReleased(instance.CatalogId, out var definition))
                skipped.Add($"{instance.CatalogId} (copy {instance.Id}): not a released player weapon");
            else
                entries.Add(new ArmoryRosterEntry(WeaponUsageRule.Project(instance), definition));
        }
        result = GameProtocolResult.One(WeaponPage(session, sequence, room, member, entries, skipped));
        return true;
    }

    /// <summary>
    /// The page in the Armory record form with task 4 and mode 4; a page that cannot be built is sent empty (count 0), because a refusal
    /// would close the whole panel.
    /// </summary>
    private static byte[] WeaponPage(GameSessionContext session, int sequence, ArenaRoomRegistry.Room room,
        ArenaRoomRegistry.Member member, List<ArmoryRosterEntry> entries, List<string> skipped)
    {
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
        ArenaRoomRegistry.Issue(member, page);
        ConsoleLog.Info($"Game[{session.ConnectionId}] room 0x{room.Id:X8} Battle Preparations weapons: " +
            string.Join(", ", page.OrderBy(row => row.Key).Select(row => $"token {row.Key} = {row.Value.CatalogId} (copy {row.Value.InstanceId})")) +
            (page.Count == 0 ? "none" : "") + (skipped.Count == 0 ? "." : $"; not listed: {string.Join("; ", skipped)}."));
        return packet;
    }

    /// <summary>
    /// 080C: every field is checked before the seat changes; any failure is the silent refusal (result −1), which leaves the client's room
    /// model as it was.
    /// </summary>
    private static byte[] Prepare(GameSessionContext session, ReadOnlySpan<byte> packet, int sequence, IGameRepository repository,
        ArenaRoomRegistry.Room room, ArenaRoomRegistry.Member member)
    {
        var handle = packet.Length >= 10 ? BinaryPrimitives.ReadInt32BigEndian(packet[6..]) : room.Id;
        var pick = ReadPick(session, packet, handle, repository, room, member, out var detail, out var reason);
        var characters = Characters(room, repository);
        if (pick is not null && characters(member) is null)
            (pick, reason) = (null, "own row not found");
        var before = member.Pick ?? ArenaRoomRegistry.SeatPick.None;
        var outcome = pick is null ? ArenaRoomRegistry.PickOutcome.Refused : ArenaRoomRegistry.TrySetPick(room, member, pick, out reason);
        if (outcome == ArenaRoomRegistry.PickOutcome.Refused)
        {
            ConsoleLog.Info($"Game[{session.ConnectionId}] room 0x{room.Id:X8} 080C {detail}: refused, {reason}.");
            return ArenaWireCodec.BuildPreparationRefusal(sequence, handle);
        }
        var shown = outcome == ArenaRoomRegistry.PickOutcome.Changed &&
            (before.WeaponInstanceId, before.WeaponCatalogId) != (pick!.WeaponInstanceId, pick.WeaponCatalogId);
        if (shown)
            PushPick(room, session.ConnectionId, characters);
        ConsoleLog.Info($"Game[{session.ConnectionId}] room 0x{room.Id:X8} 080C {detail}: " +
            (outcome == ArenaRoomRegistry.PickOutcome.Unchanged ? "unchanged."
                : shown ? "the seat now carries it; the weapon is shown to the other players." : "the seat now carries it."));
        return ArenaWireCodec.BuildTeamLoadout(GameOpcode.QuestRoomPreparation, sequence, room.Id, OwnTeam(room, member, session, characters));
    }

    /// <summary>The choice an 080C asks for, or null with the reason it may not have it.</summary>
    private static ArenaRoomRegistry.SeatPick? ReadPick(GameSessionContext session, ReadOnlySpan<byte> packet, int handle,
        IGameRepository repository, ArenaRoomRegistry.Room room, ArenaRoomRegistry.Member member, out string detail, out string reason)
    {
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
            : handle != room.Id ? $"handle 0x{handle:X8}"
            : tokenAgain != token ? $"second token {tokenAgain}"
            : dish != 0 || dishSlot != 0 ? "no Dining Effect is kept"
            : lieutenant is not (0 or ArenaWireCodec.NoLieutenant) && !LieutenantCatalog.Accepts(lieutenant) ? "no lieutenant is kept"
            : !MayChoose(room, member, out var closed) ? closed
            : "";
        if (reason.Length > 0)
            return null;
        var character = repository.GetCharacter(session.AccountId, session.CharacterId);
        if (character is null)
        {
            reason = "no character";
            return null;
        }
        var current = member.Pick ?? ArenaRoomRegistry.SeatPick.None;
        int instanceId;
        ushort catalogId;
        if (token == 0)
        {
            var shown = current.HasWeapon ? current.WeaponCatalogId : character.WeaponId;
            if (weapon != shown)
            {
                reason = $"no token, and weapon {weapon} is not the seat's {shown}";
                return null;
            }
            (instanceId, catalogId) = (current.WeaponInstanceId, current.WeaponCatalogId);
        }
        else
        {
            reason = !ArenaRoomRegistry.TryIssued(member, token, out var issued) ? "the token is not on the last weapon page"
                : issued.CatalogId != weapon ? $"token {token} is weapon {issued.CatalogId}"
                : !ParticipantLoadout.IsPlayerWeapon(weapon) || _weaponCatalog is not { } weapons || !weapons.TryGet(weapon, out _)
                    ? "not a player weapon"
                : issued.InstanceId == 0 ? (_weaponLoans.Allows(weapon) ? "" : "the weapon is not lent on this server")
                : !character.Weapons.Any(item => item.Id == issued.InstanceId && item.CatalogId == weapon) ? "the copy is no longer owned"
                : "";
            if (reason.Length > 0)
                return null;
            (instanceId, catalogId) = (issued.InstanceId, weapon);
        }
        reason = ItemRefusal(session, repository, room, special, support);
        return reason.Length > 0 ? null : new ArenaRoomRegistry.SeatPick(instanceId, catalogId, special, support)
        {
            Lieutenant = LieutenantCatalog.Normalize(lieutenant),
        };
    }

    /// <summary>Items must be held, of their button's kind, and a special item needs the room's Equipped Items On.</summary>
    private static string ItemRefusal(GameSessionContext session, IGameRepository repository, ArenaRoomRegistry.Room room,
        ushort special, ushort support)
    {
        if (special == 0 && support == 0)
            return "";
        CharacterEconomy? economy = null;
        var read = false;
        bool Held(ushort id)
        {
            if (PreparationItemLoans.Lends(id))
                return true;
            if (!read)
                (economy, read) = ((repository as ICharacterEconomyRepository)?.GetEconomy(session.AccountId, session.CharacterId), true);
            return economy is not null && economy.Items.Any(item => item.ItemId == id && item.Quantity > 0);
        }
        return special != 0 && room.Configuration[ArenaWireCodec.EquippedItemsOffset] != 0 ? "Equipped Items is Off in this room"
            : special != 0 && !IsHeldKind(special, CityMainCommands.SpecialShelf) ? $"item {special} is not a special item"
            : special != 0 && PreparationHiddenItems.Hides(special) ? $"special item {special} is hidden in this test period"
            : special != 0 && !Held(special) ? $"special item {special} is not held"
            : support != 0 && !IsHeldKind(support, CityMainCommands.SupportShelf) ? $"item {support} is not a support item"
            : support != 0 && PreparationHiddenItems.Hides(support) ? $"support item {support} is hidden in this test period"
            : support != 0 && !Held(support) ? $"support item {support} is not held"
            : "";
    }

    /// <summary>Each member's character, read once for every projection of one change.</summary>
    private static Func<ArenaRoomRegistry.Member, Character?> Characters(ArenaRoomRegistry.Room room, IGameRepository repository)
    {
        var characters = ArenaRoomRegistry.Members(room)
            .ToDictionary(item => item.ConnectionId, item => repository.GetCharacter(item.Account, item.Character));
        return item => characters.TryGetValue(item.ConnectionId, out var character) ? character : null;
    }

    /// <summary>6D03 to every other member in the room scene: the changed weapon at row wire 55.</summary>
    private static void PushPick(ArenaRoomRegistry.Room room, long except, Func<ArenaRoomRegistry.Member, Character?> characters)
    {
        if (TrySerializedPick(room, except, characters)) return;
        foreach (var other in ArenaRoomRegistry.Members(room))
        {
            if (other.ConnectionId == except || other.Phase != ArenaRoomRegistry.MemberPhase.Described) continue;
            var players = ArenaRoomRegistry.Project(room, other.ConnectionId, characters);
            ScenePresence.TryPush(other.ConnectionId, [ArenaWireCodec.BuildRoomUpdate(ArenaWireCodec.RoomJoined,
                ArenaWireCodec.BuildDescriptorBlob(room.Id, players, ArenaRoomRegistry.ConfigurationForClient(room)))], null);
        }
    }

    /// <summary>080F of a PvP room: the member's whole team at its slots (<see cref="ArenaWireCodec.BuildTeamLoadout"/>).</summary>
    private static byte[] TeamLoadout(GameSessionContext session, int sequence, IGameRepository repository,
        ArenaRoomRegistry.Room room, ArenaRoomRegistry.Member member, Character character)
    {
        var known = Characters(room, repository);
        return ArenaWireCodec.BuildTeamLoadout(GameOpcode.QuestRoomLoadout, sequence, room.Id,
            OwnTeam(room, member, session, item => ReferenceEquals(item, member) ? character : known(item)));
    }

    /// <summary>The projection with the recipient's own row, added at its real team and slot if the room no longer lists it.</summary>
    private static IReadOnlyList<ArenaWireCodec.RoomPlayer> OwnTeam(ArenaRoomRegistry.Room room, ArenaRoomRegistry.Member member,
        GameSessionContext session, Func<ArenaRoomRegistry.Member, Character?> characters)
    {
        var players = ArenaRoomRegistry.Project(room, session.ConnectionId, characters);
        if (players.Any(player => player.Recipient) || characters(member) is not { } own)
            return players;
        return
        [
            .. players.Where(player => player.Team != member.Team || player.Slot != member.Slot),
            new ArenaWireCodec.RoomPlayer(member.Team, member.Slot, own, member.Ready, true, GameWireCodec.PlayerEntityId) { Pick = member.Pick },
        ];
    }

    /// <summary>080C in the room scene from a connection whose room is gone or not yet entered.</summary>
    private static bool RefuseOrphanPreparation(GameSessionContext session, ReadOnlySpan<byte> packet, ushort opcode, int sequence,
        out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (opcode != (ushort)GameOpcode.QuestRoomPreparation || session.CurrentSceneKey != RoomSceneKey)
            return false;
        var handle = packet.Length >= 10 ? BinaryPrimitives.ReadInt32BigEndian(packet[6..]) : 0;
        ConsoleLog.Info($"Game[{session.ConnectionId}] 080C for room 0x{handle:X8} without a room to choose in: refused.");
        result = GameProtocolResult.One(ArenaWireCodec.BuildPreparationRefusal(sequence, handle));
        return true;
    }

    /// <summary>The seat's choice at the launch, checked again.</summary>
    private static ParticipantLoadout? FreezeSeat(ArenaRoomRegistry.Room room, ArenaRoomRegistry.Member member, Character character,
        int participant, List<string> notes, IGameRepository repository)
    {
        if (member.Pick is not { } pick)
            return FreezeLoadout(character, participant, notes);
        var chosen = character;
        var instanceId = 0;
        var loan = false;
        if (pick.HasWeapon)
        {
            if (ChosenWeapon(character, pick, out instanceId, out loan) is { } carried)
            {
                chosen = carried;
            }
            else
            {
                notes.Add($"p{participant} ({character.Name}): the chosen weapon {pick.WeaponCatalogId} (copy {pick.WeaponInstanceId}) " +
                    $"is no longer owned, the saved {character.WeaponId} instead");
            }
        }
        var special = pick.SpecialItemId;
        var support = pick.SupportItemId;
        if (special != 0 || support != 0)
        {
            CharacterEconomy? economy = null;
            var read = false;
            bool Held(ushort id)
            {
                if (PreparationItemLoans.Lends(id))
                    return true;
                if (!read)
                    (economy, read) = ((repository as ICharacterEconomyRepository)?.GetEconomy(member.Account, member.Character), true);
                return economy is not null && economy.Items.Any(item => item.ItemId == id && item.Quantity > 0);
            }
            if (special != 0 && PreparationHiddenItems.Hides(special))
            {
                notes.Add($"p{participant} ({character.Name}): special item {special} is hidden in this test period, none instead");
                special = 0;
            }
            if (support != 0 && PreparationHiddenItems.Hides(support))
            {
                notes.Add($"p{participant} ({character.Name}): support item {support} is hidden in this test period, none instead");
                support = 0;
            }
            if (special != 0 && (!Held(special) || room.Configuration[ArenaWireCodec.EquippedItemsOffset] != 0))
            {
                notes.Add($"p{participant} ({character.Name}): special item {special} is no longer usable, none instead");
                special = 0;
            }
            if (support != 0 && !Held(support))
            {
                notes.Add($"p{participant} ({character.Name}): support item {support} is no longer held, none instead");
                support = 0;
            }
        }
        if (FreezeLoadout(chosen, participant, notes) is not { } loadout)
        {
            notes.Add($"p{participant} ({character.Name}): no catalogs, the Battle Preparations choice is not frozen");
            return null;
        }
        return loadout with
        {
            WeaponInstanceId = loadout.Weapon.CatalogId == pick.WeaponCatalogId ? instanceId : 0,
            IsLoan = loan && loadout.Weapon.CatalogId == pick.WeaponCatalogId,
            SpecialItemId = special,
            SupportItemId = support,
            Lieutenant = LieutenantCatalog.Freeze(pick.Lieutenant, loadout.Weapon.CatalogId, participant, notes),
        };
    }
}
