using System.Buffers.Binary;
using Legacy.Server.Battle;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;
using Legacy.Server.World;

namespace Legacy.Server.Game;

public static partial class HouseVisit
{
    /// <summary>0A0B 142 / 146 [seq][task][mode][target].</summary>
    private static GameProtocolResult View(GameSessionContext session, int sequence, ushort task, byte mode, int target,
        WorldSnapshot world, IGameRepository repository, ClientWeaponCatalog weapons)
    {
        var armory = task == ArmoryView;
        try
        {
            if (!Active(session, world, out var visit, out var house) || session.CurrentSceneKey != house.Key ||
                session.PendingSceneKey != 0)
                return RefuseView(session, task, sequence, "not in a friend's House");
            if (mode != ViewMode)
                return RefuseView(session, task, sequence, $"mode {mode}");
            var slot = target & SlotMask;
            if ((target & ObjectClass) != FurnitureClass || slot >= byte.MaxValue || Placed(visit, slot) is not { } item ||
                (armory ? item.TemplateId != ArmoryTemplate : !IsWardrobe(item.TemplateId)))
                return RefuseView(session, task, sequence,
                    $"target 0x{target:X8} is not the {(armory ? "Armory" : "Wardrobe")} of character {visit.OwnerCharacter}");
            if (!FriendStore.Supports(repository) || !FriendStore.Of(repository, new FriendKey(session.AccountId, session.CharacterId))
                    .Any(entry => entry.CharacterId == visit.OwnerCharacter))
                return RefuseView(session, task, sequence, $"character {visit.OwnerCharacter} is no friend any more");
            var owner = repository.GetCharacter(visit.OwnerAccount, visit.OwnerCharacter);
            if (owner is null || owner.CreatedAt != visit.OwnerCreatedAt)
                return RefuseView(session, task, sequence, $"character {visit.OwnerCharacter} is not the one visited");
            if (armory)
            {
                var viewer = repository.GetCharacter(session.AccountId, session.CharacterId);
                if (viewer is null)
                    return RefuseView(session, task, sequence, "the character is not read");
                if (WeaponsOf(viewer, owner, sequence, mode, weapons, out var count) is not { } page)
                    return RefuseView(session, task, sequence, $"the weapons of character {owner.Id} are not listed");
                Note($"house visit: Game[{session.ConnectionId}] Armory View of character {owner.Id}: {count} weapon(s).");
                return GameProtocolResult.One(page);
            }
            var roster = GearOf(sequence, owner, repository);
            Note($"house visit: Game[{session.ConnectionId}] Wardrobe View of character {owner.Id}: {RowsOf(roster)} rows.");
            return GameProtocolResult.One(roster);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Warn($"house visit: Game[{session.ConnectionId}] {task} View refused with 0x{CityMainCommands.UnableToProcess:X8} " +
                $"({exception.GetType().Name}: {exception.Message}).");
            return GameProtocolResult.One(CityMainCommands.BuildTaskRefusal(sequence, task));
        }
    }

    private static byte[]? WeaponsOf(Character viewer, Character owner, int sequence, byte mode, ClientWeaponCatalog weapons, out int count)
    {
        byte[] packet;
        if (TestingArsenal.Current.Applies(owner) && !weapons.IsEmpty)
        {
            var rows = TestingArsenal.Rows(owner, weapons, out _);
            packet = PreparationWeaponPage.Build(sequence, rows, CityMainCommands.WeaponsTask, WeaponArsenal.Status).Packet;
            count = rows.Count;
        }
        else
        {
            count = 0;
            if (owner.Weapons.Count > (ArmorySlots.Active ? ArmorySlots.Capacity : ClientWeaponCatalog.ArmoryStorageCapacity))
                return null;
            var entries = new List<ArmoryRosterEntry>(owner.Weapons.Count);
            foreach (var instance in owner.Weapons.OrderBy(item => item.Id == owner.EquippedWeaponInstanceId ? 0 : 1).ThenBy(item => item.Id))
            {
                if (!weapons.TryGetReleased(instance.CatalogId, out var definition))
                    return null;
                entries.Add(new ArmoryRosterEntry(WeaponUsageRule.Project(WeaponUpgradeValues.Project(instance)), definition));
            }
            packet = ArmoryWireCodec.BuildRoster(sequence, entries).Packet;
            count = entries.Count;
        }
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(10), ArmoryView);
        packet[12] = TestingArsenal.Current.Applies(viewer) && !weapons.IsEmpty ? WeaponArsenal.Status : mode;
        return packet;
    }

    private static byte[] GearOf(int sequence, Character owner, IGameRepository repository)
    {
        var gear = GearCloset.Catalog;
        byte[] packet;
        if (TailorGearStore.Active(repository))
            packet = GearCrafts.Patch(GearCloset.OwnedView(sequence, owner, repository), repository, owner);
        else if (GearCrafts.InTown)
            packet = GearCrafts.Patch(GearCloset.ViewOf(sequence, owner) ?? WardrobeWireCodec.BuildRoster(sequence, owner, gear).Packet,
                repository, owner);
        else
            packet = GearCloset.ViewOf(sequence, owner) ?? WardrobeWireCodec.BuildRoster(sequence, owner, gear).Packet;
        if (packet.Length != WardrobeWireCodec.RosterPacketLength)
            throw new InvalidDataException($"The Wardrobe roster has {packet.Length} bytes, not {WardrobeWireCodec.RosterPacketLength}.");
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(10), WardrobeView);
        return packet;
    }

    /// <summary>The listed rows of each of the five groups of a roster (row r of group g at 20 + 721 g + 1 + 8 r), for the log.</summary>
    private static string RowsOf(byte[] roster)
    {
        var counts = new int[ClientGearCatalog.GroupCount];
        for (var group = 0; group < counts.Length; group++)
            for (var row = 0; row < ClientGearCatalog.RowsPerGroup; row++)
                if (BinaryPrimitives.ReadUInt16BigEndian(roster.AsSpan(20 + group * 721 + 1 + row * 8)) != 0)
                    counts[group]++;
        return string.Join(",", counts);
    }

    private static GameProtocolResult RefuseView(GameSessionContext session, ushort task, int sequence, string reason)
    {
        Note($"house visit: Game[{session.ConnectionId}] {task} View refused with 0x{CityMainCommands.UnableToProcess:X8} ({reason}).");
        return GameProtocolResult.One(CityMainCommands.BuildTaskRefusal(sequence, task));
    }
}
