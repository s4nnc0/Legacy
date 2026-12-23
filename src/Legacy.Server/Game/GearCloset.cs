using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Battle;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;
using Legacy.Server.Protocol;
using Legacy.Server.World;

namespace Legacy.Server.Game;

/// <summary>The testing closet of the House Wardrobe.</summary>
public static class GearCloset
{
    private const ushort TaskId = WardrobeWireCodec.TaskId;
    private const int PageRows = ClientGearCatalog.RowsPerGroup - 1;
    private const int CategoryBase = 10_000;

    private static GearClosetTestingRule _rule = GearClosetTestingRule.Rows;
    private static GearClosetPagesTestingRule _pages = GearClosetPagesTestingRule.Rotate;
    private static ClientGearCatalog? _catalog;
    private static ushort[][][] _lists = [];
    private static readonly ConditionalWeakTable<GameSessionContext, Pager> Pages = new();

    private sealed class Pager
    {
        public int Next;
    }

    public static GearClosetTestingRule Rule => _rule;

    /// <summary>Which rows an opening sends (testing.gearClosetPages); rotate: the next page at every opening.</summary>
    public static GearClosetPagesTestingRule PagesRule => _pages;

    /// <summary>Sets testing.gearClosetPages once at start; a value outside the enum is refused and the rule stays.</summary>
    public static void UsePages(GearClosetPagesTestingRule pages)
    {
        if (!Enum.IsDefined(pages))
            throw new ArgumentOutOfRangeException(nameof(pages), pages, "testing.gearClosetPages must be rotate or fixed.");
        _pages = pages;
    }

    /// <summary>The start line of testing.gearClosetPages.</summary>
    public static string PagesStartLine(GearClosetPagesTestingRule pages, GearClosetTestingRule closet) =>
        $"Wardrobe pages: {pages} (" + (pages == GearClosetPagesTestingRule.Fixed
            ? $"every opening of the House Wardrobe and ESC → Gear lists rows 1..{PageRows} as the first {PageRows} of the closet's " +
              "list, the same at every opening and on every connection; the worn piece keeps its row and is marked there, or " +
              $"follows as row {PageRows + 1} when it is not among them; the other pieces are not listed"
            : $"every new opening of the House Wardrobe lists the next {PageRows} rows of the closet's list, the worn piece first; " +
              "ESC → Gear the first page") +
        (closet == GearClosetTestingRule.Rows ? "; no effect: gearCloset is rows" : "") + ").";

    /// <summary>The rule and the catalog (set once at start); the lists are built once per sex and slot.</summary>
    public static void Use(GearClosetTestingRule rule, ClientGearCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        _rule = rule;
        _catalog = catalog;
        _lists = On ? BuildLists(catalog) : [];
    }

    internal static ClientGearCatalog Catalog => _catalog ?? ClientGearCatalog.Empty;

    private static bool On => _rule != GearClosetTestingRule.Rows;

    /// <summary>The piece asks no Status, or (allCapes) one the client holds after a weapon page of the server.</summary>
    public static bool StatusAllowed(ushort id) =>
        GearStats.StatusNeeded(id) is var needed && (needed == 0 ||
            _rule == GearClosetTestingRule.AllCapes && needed <= Battle.WeaponArsenal.Status);

    public static int CountOf(byte gender, ClientGearCategory category) =>
        gender < _lists.Length ? _lists[gender][(int)category].Length : 0;

    /// <summary>The closet's list of a sex and slot, strongest first (empty when the closet is off).</summary>
    public static IReadOnlyList<ushort> ListOf(byte gender, ClientGearCategory category) =>
        gender < _lists.Length ? _lists[gender][(int)category] : [];

    private static ushort[][][] BuildLists(ClientGearCatalog catalog)
    {
        var lists = new ushort[2][][];
        for (byte gender = 0; gender < 2; gender++)
        {
            lists[gender] = new ushort[ClientGearCatalog.GroupCount][];
            for (var group = 0; group < ClientGearCatalog.GroupCount; group++)
            {
                var category = (ClientGearCategory)group;
                var ids = new List<ushort>();
                for (var id = group * CategoryBase; id < (group + 1) * CategoryBase && id <= GearStats.HighestId; id++)
                    if (id != 0 && StatusAllowed((ushort)id) && catalog.IsWearable((ushort)id, category, gender))
                        ids.Add((ushort)id);
                lists[gender][group] = ids
                    .OrderByDescending(id => GearStats.ElementOf(id).Type > 0)
                    .ThenByDescending(id => CoreSum(GearStats.Of(id)))
                    .ThenByDescending(id => GearStats.ElementOf(id).Stars)
                    .ThenBy(id => id)
                    .ToArray();
            }
        }
        return lists;
    }

    private static int CoreSum(GearStatLine line) => line.Attack + line.Damage + line.Defense + line.Life + line.Musou;

    /// <summary>Task 144's data and action when the closet is on; everything else goes on to the Wardrobe.</summary>
    public static bool TryProcess(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (((!On || _lists.Length == 0) && !TailorGearStore.Active(repository)) || _catalog is null || packet.Length < 13 ||
            session.AccountId <= 0 || session.CharacterId <= 0)
            return false;
        var opcode = (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(packet);
        if (opcode is not (GameOpcode.SceneTaskData or GameOpcode.SceneTaskAction) ||
            BinaryPrimitives.ReadUInt16BigEndian(packet[6..]) != TaskId)
            return false;
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        var mode = packet[8];
        var target = BinaryPrimitives.ReadInt32BigEndian(packet[9..]);
        var character = repository.GetCharacter(session.AccountId, session.CharacterId);
        if (character is null)
            return false;
        if (opcode == GameOpcode.SceneTaskData)
        {
            if (packet.Length != 13)
                return false;
            if (GearCrafts.InTown) result = GameProtocolResult.One(GearCrafts.Patch(Roster(session, character, world, sequence, mode, target, repository), repository, character)); else
            result = GameProtocolResult.One(Roster(session, character, world, sequence, mode, target, repository));
            return true;
        }
        if (packet.Length < 15 || BinaryPrimitives.ReadUInt16BigEndian(packet[13..]) is var length && packet.Length != 15 + length)
            return false;
        result = Equip(session, character, world, repository, sequence, mode, target, packet[15..]);
        return true;
    }

    private static byte[] Roster(GameSessionContext session, Character character, WorldSnapshot world, int sequence, byte mode, int target, IGameRepository repository)
    {
        if (session.PendingSceneKey != 0 || mode != WardrobeWireCodec.InteractionMode || !IsWardrobe(session, character, world, target) ||
            character.Gender > 1)
        {
            session.Wardrobe.Clear();
            return WardrobeWireCodec.BuildRosterFailure(sequence);
        }
        if (TailorGearStore.Active(repository))
        {
            try
            {
                var owned = OwnedRows(character, repository, Pages.GetOrCreateValue(session).Next++);
                var worn = WearableOnly(WardrobeWireCodec.EquipmentInWireOrder(character), character.Gender);
                session.Wardrobe.Set(character.Id, session.CurrentSceneKey, target, character.Gender, owned);
                return Write(sequence, character.Gender, owned, worn);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or TimeoutException)
            {
                session.Wardrobe.Clear();
                ConsoleLog.Warning($"Game[{session.ConnectionId}] Owned wardrobe read failed: {ex.GetType().Name}.");
                return WardrobeWireCodec.BuildRosterFailure(sequence);
            }
        }
        if (_pages == GearClosetPagesTestingRule.Fixed)
            return FixedRoster(session, character, sequence, target);
        var pager = Pages.GetOrCreateValue(session);
        if (HouseLoomSew.TryTakeWardrobePage(session, character, out var sewnPage)) pager.Next = sewnPage;
        var page = pager.Next++;
        var equipped = WearableOnly(WardrobeWireCodec.EquipmentInWireOrder(character), character.Gender);
        var groups = new ushort[ClientGearCatalog.GroupCount][];
        for (var group = 0; group < groups.Length; group++)
            groups[group] = PageOf(_lists[character.Gender][group], equipped[group], page);
        session.Wardrobe.Set(character.Id, session.CurrentSceneKey, target, character.Gender, groups);
        ConsoleLog.Info($"Game[{session.ConnectionId}] Wardrobe closet page {page} for character {character.Id}: " +
            $"{string.Join(",", groups.Select(group => group.Length))} rows of " +
            $"{string.Join(",", Enumerable.Range(0, groups.Length).Select(group => _lists[character.Gender][group].Length))}.");
        return Write(sequence, character.Gender, groups, equipped);
    }

    private static ushort[][] OwnedRows(Character character, IGameRepository repository, int page)
    {
        var groups = TailorGearStore.Groups(repository, character, Catalog);
        var worn = WearableOnly(WardrobeWireCodec.EquipmentInWireOrder(character), character.Gender);
        for (var part = 0; part < groups.Length; part++)
            if (groups[part].Length > ClientGearCatalog.RowsPerGroup)
                groups[part] = PageOf(groups[part], worn[part], page & int.MaxValue);
        return groups;
    }

    internal static byte[] OwnedView(int sequence, Character character, IGameRepository repository) =>
        Write(sequence, character.Gender, OwnedRows(character, repository, 0),
            WearableOnly(WardrobeWireCodec.EquipmentInWireOrder(character), character.Gender));

    /// <summary>
    /// ESC → Gear (task 5, view only) with the closet on: the first page, the equipped pieces first and marked worn (the stock roster lists
    /// a worn piece only at +0).
    /// </summary>
    public static byte[]? ViewOf(int sequence, Character character)
    {
        if (!On || _lists.Length == 0 || character.Gender > 1)
            return null;
        var equipped = WearableOnly(WardrobeWireCodec.EquipmentInWireOrder(character), character.Gender);
        if (_pages == GearClosetPagesTestingRule.Fixed)
            return Write(sequence, character.Gender, FixedGroups(character.Gender, equipped), equipped);
        var groups = new ushort[ClientGearCatalog.GroupCount][];
        for (var group = 0; group < groups.Length; group++)
            groups[group] = PageOf(_lists[character.Gender][group], equipped[group], 0);
        return Write(sequence, character.Gender, groups, equipped);
    }

    /// <summary>
    /// Task 144 under <see cref="GearClosetPagesTestingRule.Fixed"/>: the same rows at every opening, so no pager is kept for the
    /// connection; the rows sent are the ones the Equip resolves the client's picks against.
    /// </summary>
    private static byte[] FixedRoster(GameSessionContext session, Character character, int sequence, int target)
    {
        var equipped = WearableOnly(WardrobeWireCodec.EquipmentInWireOrder(character), character.Gender);
        var groups = FixedGroups(character.Gender, equipped);
        session.Wardrobe.Set(character.Id, session.CurrentSceneKey, target, character.Gender, groups);
        ConsoleLog.Info($"Game[{session.ConnectionId}] Wardrobe closet fixed for character {character.Id}: " +
            $"{string.Join(",", groups.Select(group => group.Length))} rows of " +
            $"{string.Join(",", Enumerable.Range(0, groups.Length).Select(group => _lists[character.Gender][group].Length))}, worn rows " +
            $"{string.Join(",", Enumerable.Range(0, groups.Length).Select(group => FixedRowOf(groups[group], equipped[group])))}.");
        return Write(sequence, character.Gender, groups, equipped);
    }

    private static ushort[][] FixedGroups(byte gender, ushort[] equipped)
    {
        var groups = new ushort[ClientGearCatalog.GroupCount][];
        for (var group = 0; group < groups.Length; group++)
            groups[group] = FixedPageOf(_lists[gender][group], equipped[group]);
        return groups;
    }

    /// <summary>The list's first 89 rows, whatever is worn.</summary>
    public static ushort[] FixedPageOf(ushort[] list, ushort worn)
    {
        ArgumentNullException.ThrowIfNull(list);
        if (GearSlots.Active)
            return GearSlots.FixedPageOf(list, worn);
        var count = Math.Min(list.Length, PageRows);
        var outside = worn != 0 && Array.IndexOf(list, worn, 0, count) < 0;
        var rows = new ushort[count + (outside ? 1 : 0)];
        Array.Copy(list, rows, count);
        if (outside)
            rows[count] = worn;
        return rows;
    }

    /// <summary>The row of the worn piece among the rows sent (1-based), 0 for none: the client's pick for that slot.</summary>
    private static int FixedRowOf(ushort[] rows, ushort worn) => worn == 0 ? 0 : Array.IndexOf(rows, worn) + 1;

    /// <summary>The equipped piece first (when it is wearable), then page <paramref name="page"/> of the list, wrapping.</summary>
    public static ushort[] PageOf(ushort[] list, ushort equipped, int page)
    {
        var rows = new List<ushort>(ClientGearCatalog.RowsPerGroup);
        if (equipped != 0)
            rows.Add(equipped);
        if (list.Length > 0)
        {
            var pages = (list.Length + PageRows - 1) / PageRows;
            var start = page % pages * PageRows;
            for (var index = start; index < list.Length && rows.Count < ClientGearCatalog.RowsPerGroup; index++)
                if (list[index] != equipped)
                    rows.Add(list[index]);
        }
        return [.. rows];
    }

    /// <summary>The Wardrobe's 3,625-byte roster (the layout of <see cref="WardrobeWireCodec.BuildRoster"/>) with these rows.</summary>
    public static byte[] Write(int sequence, byte gender, IReadOnlyList<ushort[]> groups, IReadOnlyList<ushort> equipped)
    {
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, GameOpcode.SceneTaskData);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        writer.WriteUInt16(TaskId);
        writer.WriteByte(0);
        writer.WriteUInt16(0);
        writer.WriteByte(gender);
        writer.WriteInt32(0);
        for (var group = 0; group < ClientGearCatalog.GroupCount; group++)
        {
            var rows = groups[group];
            var selected = equipped[group] != 0 && rows.Length > 0 && rows[0] == equipped[group] ? 1 : 0;
            // The client sends this byte back unchanged at Confirm for a slot the player did not touch, so under fixed it is the worn
            // piece's own row; a 0 there would save the slot empty.
            if (_pages == GearClosetPagesTestingRule.Fixed)
                selected = FixedRowOf(rows, equipped[group]);
            writer.WriteByte((byte)selected);
            for (var row = 0; row < ClientGearCatalog.RowsPerGroup; row++)
            {
                if (row >= rows.Length)
                {
                    writer.WriteBytes(new byte[8]);
                    continue;
                }
                var (type, stars) = GearStats.ElementOf(rows[row]);
                var element = type is > 0 and <= 5 && stars is > 0 and <= 15;
                writer.WriteUInt16(rows[row]);
                writer.WriteByte(0); // Colour: the default dye
                writer.WriteByte(0); // Not locked (byte 3 ≠ 0 is refused, flag 0x80)
                writer.WriteByte(element ? (byte)100 : (byte)1);
                writer.WriteByte(element ? (byte)(type << 4 | stars) : (byte)0);
                writer.WriteByte(0);
                writer.WriteByte(0); // No per-row flag
            }
        }
        var packet = writer.ToArray();
        // Bytes 16..19, the u32 after the sex byte: the capacity a body part.
        if (GearSlots.Active) GearSlots.WriteCapacity(packet, GearSlots.RosterCapacityAt);
        if (packet.Length != WardrobeWireCodec.RosterPacketLength)
            throw new InvalidOperationException("The closet roster has an invalid wire length.");
        return packet;
    }

    private static GameProtocolResult Equip(GameSessionContext session, Character character, WorldSnapshot world, IGameRepository repository,
        int sequence, byte mode, int target, ReadOnlySpan<byte> selections)
    {
        if (selections.Length != ClientGearCatalog.GroupCount || mode != WardrobeWireCodec.InteractionMode ||
            session.PendingSceneKey != 0 || !IsWardrobe(session, character, world, target) ||
            !session.Wardrobe.TryResolve(session.CharacterId, session.CurrentSceneKey, target, selections, out var gender, out var ids) ||
            gender != character.Gender)
            return GameProtocolResult.One(WardrobeWireCodec.BuildActionFailure(sequence));
        var equipped = WardrobeWireCodec.EquipmentInWireOrder(character);
        for (var group = 0; group < ids.Length; group++)
            if (ids[group] != 0 && !(_catalog!.IsWearable(ids[group], (ClientGearCategory)group, character.Gender) &&
                                     (StatusAllowed(ids[group]) || ids[group] == equipped[group])))
                return GameProtocolResult.One(WardrobeWireCodec.BuildActionFailure(sequence));
        try
        {
            Character? dressed;
            if (TailorGearStore.Active(repository))
            {
                var owned = TailorGearStore.Groups(repository, character, Catalog);
                for (var group = 0; group < ids.Length; group++)
                    if (ids[group] != 0 && !owned[group].Contains(ids[group]))
                        return GameProtocolResult.One(WardrobeWireCodec.BuildActionFailure(sequence));
                dressed = TailorGearStore.Wear(repository, CharacterProgressIdentity.Of(character), ids, Catalog);
            }
            else dressed = repository.UpdateCharacterEquipment(session.AccountId, session.CharacterId, ids);
            if (dressed is null)
                return GameProtocolResult.One(WardrobeWireCodec.BuildActionFailure(sequence));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or TimeoutException)
        {
            ConsoleLog.Warning($"Game[{session.ConnectionId}] closet equipment for character {session.CharacterId} not saved: " +
                $"{exception.Message} (the Wardrobe gets a failure).");
            return GameProtocolResult.One(WardrobeWireCodec.BuildActionFailure(sequence));
        }
        session.Wardrobe.Clear();
        var gear = GearStats.Sum(ids);
        ConsoleLog.Success($"Game[{session.ConnectionId}] saved closet equipment for character {session.CharacterId}: " +
            $"{string.Join(',', ids)} ({gear}).");
        return GameProtocolResult.Aggregate(WardrobeWireCodec.BuildActionSuccess(sequence, character.Gender),
            WardrobeWireCodec.BuildAppearanceInvalidation());
    }

    /// <summary>The worn pieces the closet lists as worn.</summary>
    private static ushort[] WearableOnly(ushort[] worn, byte gender)
    {
        for (var group = 0; group < worn.Length; group++)
            if (worn[group] != 0 && _catalog?.IsWearable(worn[group], (ClientGearCategory)group, gender) != true)
                worn[group] = 0;
        return worn;
    }

    /// <summary>The Wardrobe's own target check: a placed native Wardrobe template in the character's house scene.</summary>
    private static bool IsWardrobe(GameSessionContext session, Character character, WorldSnapshot world, int target)
    {
        var slot = target & 0x00FFFFFF;
        if ((target & unchecked((int)0xFF000000)) != 0x01000000 || slot >= byte.MaxValue ||
            !world.TryGetScene(session.CurrentSceneKey, out var scene) || scene.Kind != SceneKind.House)
            return false;
        // testing.tailorGearPreview off: a placed template 3 only (ClickMenu.HouseVariants).
        if (!ClickMenu.HouseVariants)
        {
            if (character.HouseFurniture is { } stock)
                return stock.Any(item => item.Slot == slot && item.TemplateId == 3 && item.Orientation != HouseFurnitureItem.StoredOrientation);
            return scene.Objects.Any(item => item.Slot == slot && item.TemplateId == 3 && item.Orientation != HouseFurnitureItem.StoredOrientation);
        }
        if (character.HouseFurniture is { } furniture)
            return furniture.Any(item => item.Slot == slot && Scenario.RetailHouse.IsWardrobe(item.TemplateId) && item.Orientation != HouseFurnitureItem.StoredOrientation);
        return scene.Objects.Any(item => item.Slot == slot && Scenario.RetailHouse.IsWardrobe(item.TemplateId) && item.Orientation != HouseFurnitureItem.StoredOrientation);
    }
}
