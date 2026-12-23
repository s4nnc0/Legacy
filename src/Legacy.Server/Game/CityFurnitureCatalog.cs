using Legacy.Server.Domain;
using Legacy.Server.World;

namespace Legacy.Server.Game;

public static class CityFurnitureCatalog
{
    public const uint Price = 1000;
    public const int MaximumNativeRows = 100;
    public const int BatchSize = 70;
    public static IReadOnlyList<ushort> All { get; } = Array.AsReadOnly(
        Enumerable.Range(1, 306).Select(id => (ushort)id).Where(Valid).ToArray());
    public static int BatchCount => (All.Count + BatchSize - 1) / BatchSize;

    public static bool Valid(ushort id) =>
        id is >= 1 and <= 306 && id is not (>= 44 and <= 49 or 160 or 161 or >= 285 and <= 304);

    public static ushort[] Batch(int index) =>
        All.Skip(index * BatchSize).Take(BatchSize).ToArray();

    // The four configured native house tiers have capacities 50, 100, 150, 200.
    internal static int HouseLimit(Scene scene) =>
        scene.SceneDataHeader is { Length: 10 } && scene.SceneDataHeader[0] is >= 1 and <= 4
            ? 50 * scene.SceneDataHeader[0] : 50;

    internal static readonly ushort[] Wardrobes = [3, 12, 13, 42, 221, 222, 223];
    internal static readonly ushort[] StorageChests = [66, 67, 68];
    internal static readonly ushort[] Shelves = [50, 14, 15];

    internal static int CountOf(IReadOnlyList<HouseFurnitureItem> rows, ushort template) =>
        rows.Count(item => item.TemplateId == template);

    internal const int ArmoryCapacity = 72;
    internal static int ArmorySlotsOf(IReadOnlyList<HouseFurnitureItem> rows) => 4 * CountOf(rows, 5);

    internal static bool CanBuy(IReadOnlyList<HouseFurnitureItem> rows, ushort template, int limit)
    {
        if (!Valid(template) || rows.Count >= limit || rows.Count >= FurnitureStorageWireCodec.FurnitureSlotCount)
            return false;
        var owned = CountOf(rows, template);
        if (Wardrobes.Contains(template) || StorageChests.Contains(template))
            return owned == 0;
        return template switch
        {
            5 => ArmorySlotsOf(rows) + 4 <= ArmoryCapacity,
            50 => owned < 6,
            14 => owned < 5,
            15 => owned < 1,
            60 or 62 => CountOf(rows, 60) + CountOf(rows, 62) == 0,
            _ => true,
        };
    }

    internal static HouseFurnitureItem? NewStoredRow(IReadOnlyList<HouseFurnitureItem> rows, ushort id, int limit)
    {
        if (!CanBuy(rows, id, limit))
            return null;
        var taken = rows.Select(row => row.Slot).ToHashSet();
        for (var slot = 0; slot < FurnitureStorageWireCodec.FurnitureSlotCount; slot++)
            if (!taken.Contains((byte)slot))
                return new HouseFurnitureItem((byte)slot, new byte[HouseFurnitureItem.WirePrefixLength],
                    HouseFurnitureItem.StoredOrientation, id, 0, 0, 0).Validate();
        return null;
    }
}
