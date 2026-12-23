using Legacy.Server.Configuration;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;
using Legacy.Server.Protocol;

namespace Legacy.Server.Game.Scenario;

/// <summary>
/// The gear a character owns under <see cref="ProgressionTestingRule.Retail"/> (<see cref="CharacterProgress.OwnedGear"/>): the retail
/// Wardrobe listed the pieces a character owned, at most 5 a part, never the whole catalog.
/// </summary>
public static class RetailWardrobe
{
    /// <summary>The pieces a part holds.</summary>
    public const int PartCapacity = SpoilsReport.WardrobeCapacity;

    /// <summary>The most pieces of a report's gear list and its wire offset.</summary>
    public const int MaximumGear = 16, GearAt = SettlementCodec.GearAcquiredAt;

    /// <summary>C2S 035F: the Acquire bytes of the gear body[121 + i] and the Wardrobe discards body[137 + part·90 + row].</summary>
    public const int GearAcquireAt = 121, WardrobeDiscardAt = 137;

    /// <summary>The first catalog id of each part's block (Head 0, Torso 10 000, Arms 20 000, Legs 30 000, Cape 40 000).</summary>
    private const int PartBlock = 10_000;

    [ThreadStatic] private static ClientGearCatalog? t_gear;

    /// <summary>
    /// The gear catalog of the processor whose packet is answered on this thread (<see cref="FirstBattleReport.Around"/> sets it).
    /// </summary>
    public static ClientGearCatalog Gear => t_gear ?? ClientGearCatalog.Empty;

    /// <summary>Sets the catalog the House report reads on this thread.</summary>
    public static void UseForReport(ClientGearCatalog? gear) => t_gear = gear;

    /// <summary>The part of catalog id <paramref name="catalogId"/> by its block, or null above the Cape's.</summary>
    public static ClientGearCategory? PartOf(ushort catalogId) =>
        catalogId / PartBlock < ClientGearCatalog.GroupCount ? (ClientGearCategory)(catalogId / PartBlock) : null;

    public static ushort[][] GroupsOf(Character character, CharacterProgress? progress, ClientGearCatalog gear)
    {
        ArgumentNullException.ThrowIfNull(character);
        ArgumentNullException.ThrowIfNull(gear);
        var worn = WardrobeWireCodec.EquipmentInWireOrder(character);
        var groups = new ushort[ClientGearCatalog.GroupCount][];
        for (var part = 0; part < groups.Length; part++)
        {
            var category = (ClientGearCategory)part;
            var list = new List<ushort>(PartCapacity);
            var wornListed = worn[part] != 0 && gear.IsWearable(worn[part], category, character.Gender);
            if (wornListed)
                list.Add(worn[part]);
            var wornSkipped = !wornListed;
            foreach (var piece in progress?.OwnedGear ?? [])
            {
                if (piece is null || piece.Part != part || piece.CatalogId == 0)
                    continue;
                if (!wornSkipped && piece.CatalogId == worn[part])
                {
                    wornSkipped = true;
                    continue;
                }
                if (list.Count < PartCapacity && gear.IsWearable(piece.CatalogId, category, character.Gender))
                    list.Add(piece.CatalogId);
            }
            groups[part] = [.. list];
        }
        return groups;
    }

    public static bool WornAt(Character character, ushort[][] groups, int part) =>
        groups[part].Length > 0 && WardrobeWireCodec.EquipmentInWireOrder(character)[part] is var worn && worn != 0 && groups[part][0] == worn;

    /// <summary>The groups as <see cref="CharacterProgress.OwnedGear"/> keeps them (part by part, the worn piece first).</summary>
    public static IReadOnlyList<OwnedGearPiece> Flatten(IReadOnlyList<IReadOnlyList<ushort>> groups) =>
        [.. groups.SelectMany((list, part) => list.Select(id => new OwnedGearPiece((byte)part, id)))];

    public static WardrobeRoster Roster(int sequence, Character character, CharacterProgress? progress, ClientGearCatalog gear)
    {
        var groups = GroupsOf(character, progress, gear);
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, GameOpcode.SceneTaskData);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        writer.WriteUInt16(WardrobeWireCodec.TaskId);
        writer.WriteByte(0);
        writer.WriteUInt16(0);
        writer.WriteByte(character.Gender);
        writer.WriteInt32(GearSlots.Active ? GearSlots.Capacity : 0);
        writer.WriteBytes(Groups(character, groups));
        var packet = writer.ToArray();
        if (packet.Length != WardrobeWireCodec.RosterPacketLength)
            throw new InvalidOperationException("The wardrobe roster has an invalid wire length.");
        return new WardrobeRoster(packet, groups);
    }

    public static WardrobeRoster Roster(int sequence, Character character, IGameRepository repository, ClientGearCatalog gear) =>
        Roster(sequence, character, ProgressOf(repository, character), gear);

    /// <summary>The character's progress record, or null (none kept, or the storage failed: the worn pieces alone are listed).</summary>
    public static CharacterProgress? ProgressOf(IGameRepository repository, Character character)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(character);
        try
        {
            return CharacterProgressStore.Of(repository)?.GetProgress(character.AccountId, character.Id);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// The five groups on the wire (task 144's and S2C 035B's Wardrobe): a part's u8, then 90 × 8 bytes (the record of
    /// <see cref="WardrobeWireCodec"/>).
    /// </summary>
    public static byte[] Groups(Character character, ushort[][] groups)
    {
        ArgumentNullException.ThrowIfNull(groups);
        if (groups.Length != ClientGearCatalog.GroupCount || groups.Any(list => list is null || list.Length > ClientGearCatalog.RowsPerGroup || list.Contains((ushort)0)))
            throw new ArgumentException("The Wardrobe is five groups of at most 90 pieces, none 0.", nameof(groups));
        var bytes = new byte[ClientGearCatalog.GroupCount * (1 + ClientGearCatalog.RowsPerGroup * 8)];
        for (var part = 0; part < groups.Length; part++)
        {
            var at = part * (1 + ClientGearCatalog.RowsPerGroup * 8);
            bytes[at] = (byte)(WornAt(character, groups, part) ? 1 : 0);
            for (var row = 0; row < groups[part].Length; row++)
            {
                var record = at + 1 + row * 8;
                bytes[record] = (byte)(groups[part][row] >> 8);
                bytes[record + 1] = (byte)groups[part][row];
                bytes[record + 4] = 1;
            }
        }
        return bytes;
    }

    public static IReadOnlyList<ushort> DrawnGear(QuestBattleRecord record, Character character, byte status, ClientGearCatalog gear)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(character);
        ArgumentNullException.ThrowIfNull(gear);
        var drawn = new List<ushort>();
        foreach (var id in SpoilsReport.Keeps(record) ? record.Gear ?? [] : [])
            if (drawn.Count < MaximumGear && Takes(id, character.Gender, status, gear))
                drawn.Add(id);
        return drawn.AsReadOnly();
    }

    /// <summary>Whether piece <paramref name="catalogId"/> may be among the spoils of a character of that sex and Status.</summary>
    public static bool Takes(ushort catalogId, byte gender, byte status, ClientGearCatalog gear) =>
        catalogId != 0 && PartOf(catalogId) is { } part && gear.IsWearable(catalogId, part, gender) && Battle.GearStats.StatusNeeded(catalogId) <= status;

    public static (IReadOnlyList<OwnedGearPiece>? Owned, string Text) Decide(IReadOnlyList<ushort> drawn, ReadOnlySpan<byte> body, Character character,
        CharacterProgress progress, ClientGearCatalog gear)
    {
        ArgumentNullException.ThrowIfNull(drawn);
        ArgumentNullException.ThrowIfNull(character);
        ArgumentNullException.ThrowIfNull(progress);
        if (body.Length != SettlementCodec.DecisionsBodyLength)
            throw new ArgumentException($"The body of C2S 035F is {SettlementCodec.DecisionsBodyLength} bytes.", nameof(body));
        var groups = GroupsOf(character, progress, gear);
        var kept = new List<ushort>[groups.Length];
        var notes = new List<string>();
        var changed = false;
        for (var part = 0; part < groups.Length; part++)
        {
            kept[part] = [];
            for (var row = 0; row < groups[part].Length; row++)
            {
                if (body[WardrobeDiscardAt + part * ClientGearCatalog.RowsPerGroup + row] == 1)
                {
                    if (row == 0 && WornAt(character, groups, part))
                    {
                        notes.Add($"the worn gear {groups[part][row]} kept");
                    }
                    else
                    {
                        notes.Add($"gear {groups[part][row]} discarded");
                        changed = true;
                        continue;
                    }
                }
                kept[part].Add(groups[part][row]);
            }
        }
        for (var piece = 0; piece < drawn.Count; piece++)
        {
            if (body[GearAcquireAt + piece] != 1)
            {
                notes.Add($"gear {drawn[piece]} left");
                continue;
            }
            if (PartOf(drawn[piece]) is not { } part)
                continue;
            if (kept[(int)part].Count >= PartCapacity)
            {
                notes.Add($"gear {drawn[piece]} not taken (the Wardrobe holds {PartCapacity} a part)");
                continue;
            }
            kept[(int)part].Add(drawn[piece]);
            changed = true;
            notes.Add($"gear {drawn[piece]} acquired");
        }
        // A part's pieces the catalog cannot draw stay owned (not listed, not counted): they are kept after the listed ones.
        var owned = Flatten(kept);
        if (changed)
            owned = [.. owned, .. Unlisted(character, progress, groups)];
        return (changed ? owned : null, string.Join("; ", notes));
    }

    /// <summary>The owned pieces <see cref="GroupsOf"/> leaves out (the catalog cannot draw them, or past 5): kept as they are.</summary>
    private static IEnumerable<OwnedGearPiece> Unlisted(Character character, CharacterProgress progress, ushort[][] groups)
    {
        var listed = groups.Select(list => list.ToList()).ToArray();
        var worn = WardrobeWireCodec.EquipmentInWireOrder(character);
        foreach (var piece in progress.OwnedGear ?? [])
        {
            if (piece is null || piece.Part >= listed.Length || piece.CatalogId == 0)
                continue;
            if (listed[piece.Part].Remove(piece.CatalogId))
                continue;
            if (piece.CatalogId == worn[piece.Part])
                continue;
            yield return piece;
        }
    }
}
