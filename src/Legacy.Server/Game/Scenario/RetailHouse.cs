using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;
using Legacy.Server.World;

namespace Legacy.Server.Game.Scenario;

/// <summary>
/// A new character's House under <see cref="ProgressionTestingRule.Retail"/>, in one place: every hook of the progression that furnishes
/// the House, draws it or counts what it holds reads it.
/// </summary>
public static class RetailHouse
{
    /// <summary>"Bed": table 1 key 1, model 26.</summary>
    public const ushort BedTemplate = 1;

    /// <summary>"Desk": table 1 key 2, model 223.</summary>
    public const ushort DeskTemplate = 2;

    /// <summary>"Wardrobe", the simple one: table 1 key 42, model 28, 5 pieces a body part.</summary>
    public const ushort WardrobeTemplate = 42;

    /// <summary>"Armory": table 1 key 5, model 27, 4 weapons.</summary>
    public const ushort ArmoryTemplate = 5;

    /// <summary>"War Records": table 1 key 8, model 30.</summary>
    public const ushort WarRecordsTemplate = 8;

    /// <summary>The gear pieces a body part of the new character's Wardrobe holds: table 1 key 42, byte +4 (26:982).</summary>
    public const int WardrobeCapacity = 5;

    /// <summary>The item types a character holds with no shelf placed.</summary>
    public const byte ItemTypes = 30;

    /// <summary>House header byte 0, the level: 1 "Small House", LoadData/4003/0000.bin table 0 row 0, capacity 50.</summary>
    public const byte Level = 1;

    /// <summary>The House scene whose header carries <see cref="Level"/> (scene-routes.json "house", key 0x01000001).</summary>
    public const string HouseSceneId = "house";

    /// <summary>House header byte +1, the Wall: 1 "Wood Floor" (26:5).</summary>
    public const byte Wall = 1;

    /// <summary>House header byte +2, the Carpet: 0, none.</summary>
    public const byte Carpet = 0;

    /// <summary>House header byte +3, the Lights: 1 "Candle" (26:12).</summary>
    public const byte Lights = 1;

    private const int HeaderLength = 10;

    /// <summary>
    /// The slots of the five pieces: those of the same kinds in the starter roster (scene-routes.json "house" sceneObjects).
    /// </summary>
    public const byte BedSlot = 0, DeskSlot = 1, WardrobeSlot = 2, ArmorySlot = 4, WarRecordsSlot = 7;

    /// <summary>The five pieces in the Small House: cells of table 0 row 0 (west wall for the Bed, north wall for the others).</summary>
    private static readonly HouseFurnitureItem[] Rows =
    [
        Row(BedSlot, BedTemplate, 3, 420, 619),
        Row(DeskSlot, DeskTemplate, 0, 520, 520),
        Row(WardrobeSlot, WardrobeTemplate, 0, 460, 520),
        Row(ArmorySlot, ArmoryTemplate, 0, 440, 520),
        Row(WarRecordsSlot, WarRecordsTemplate, 0, 540, 520),
    ];

    /// <summary>The five pieces as the client's editor placed them in the Mansion (level 4, table 0 row 3).</summary>
    private static readonly HouseFurnitureItem[] Level4Rows =
    [
        Row(BedSlot, BedTemplate, 3, 520, 459),
        Row(DeskSlot, DeskTemplate, 0, 540, 420),
        Row(WardrobeSlot, WardrobeTemplate, 0, 540, 380),
        Row(ArmorySlot, ArmoryTemplate, 0, 500, 380),
        Row(WarRecordsSlot, WarRecordsTemplate, 3, 440, 539),
    ];

    /// <summary>The rows a new character stores at its creation, a copy ordered by slot.</summary>
    public static IReadOnlyList<HouseFurnitureItem> Layout => [.. Rows.Select(row => row.Snapshot())];

    /// <summary>The House Wardrobes of the client.</summary>
    public static bool IsWardrobe(int templateId) => templateId is 3 or 12 or 13 or 42 or 221 or 222 or 223;

    public static bool IsWardrobeAt(int slot, IReadOnlyList<HouseFurnitureItem>? rows) =>
        rows is not null && rows.Any(item => item.Slot == slot && IsWardrobe(item.TemplateId) &&
            item.Orientation != HouseFurnitureItem.StoredOrientation);

    /// <summary>Whether the House roster holds the lieutenant of <paramref name="slot"/>: none until one is hired.</summary>
    public static bool IsHired(int slot) => false;

    /// <summary>
    /// A House scene with the new House's remodel in header bytes +1..+3 (Wall, Carpet, Lights) and, for the scene "house", its level in
    /// byte 0; any other scene as it is.
    /// </summary>
    public static Scene WithRemodel(Scene scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        if (scene.Kind != SceneKind.House || scene.SceneDataHeader.Length != HeaderLength)
            return scene;
        var header = scene.SceneDataHeader.ToArray();
        if (scene.Id == HouseSceneId) header[0] = Level;
        header[1] = Wall;
        header[2] = Carpet;
        header[3] = Lights;
        return scene with { SceneDataHeader = header };
    }

    /// <summary>After the creation.</summary>
    public static Character? Apply(IGameRepository repository, Character? created)
    {
        ArgumentNullException.ThrowIfNull(repository);
        if (created is null || created.HouseFurniture is not null)
            return created;
        var layout = Layout;
        try
        {
            var furnished = repository.UpdateHouseFurniture(created.AccountId, created.Id, layout);
            if (furnished is null)
            {
                ConsoleLog.Warning($"House layout: character '{created.Name}' (ID {created.Id}) was not found for its {layout.Count} " +
                    "retail rows; it keeps the starter roster.");
                return created;
            }
            ConsoleLog.Info($"House layout: character '{furnished.Name}' (ID {furnished.Id}) starts with the {layout.Count} retail rows " +
                $"(Bed {BedTemplate}, Desk {DeskTemplate}, Wardrobe {WardrobeTemplate}, Armory {ArmoryTemplate}, War Records " +
                $"{WarRecordsTemplate}).");
            return furnished;
        }
        catch (Exception failure) when (failure is IOException or InvalidDataException or UnauthorizedAccessException or TimeoutException)
        {
            ConsoleLog.Warning($"House layout: the {layout.Count} retail rows of character '{created.Name}' (ID {created.Id}) were not " +
                $"stored ({failure.GetType().Name}: {failure.Message}); it keeps the starter roster.");
            return created;
        }
    }

    /// <summary>
    /// The start line of testing.houseLayout under retail: the new House; <paramref name="rule"/>, the configuration's (starter, the
    /// default, since retail refuses another), is not in force.
    /// </summary>
    public static string LayoutStartLine(HouseLayoutTestingRule rule) =>
        $"House layout of new characters: retail (testing.progression retail; the rule {rule} is not in force: a new character " +
        $"stores the five pieces the client's House editor requires, Bed {BedTemplate}, Desk {DeskTemplate}, Wardrobe " +
        $"{WardrobeTemplate} ({WardrobeCapacity} pieces a body part), Armory {ArmoryTemplate} and War Records {WarRecordsTemplate}, in " +
        $"slots {BedSlot}, {DeskSlot}, {WardrobeSlot}, {ArmorySlot}, {WarRecordsSlot}; the House is a Small House (level {Level}), drawn " +
        "Wood Floor, no carpet, Candle; " +
        $"{ItemTypes} item types; no lieutenant until one is hired).";

    public static void Reseat(IGameRepository repository, int accountId, int characterId)
    {
        ArgumentNullException.ThrowIfNull(repository);
        try
        {
            var character = repository.GetCharacter(accountId, characterId);
            if (character?.HouseFurniture is not { } rows)
                return;
            var placed = rows.Where(row => row.Orientation != HouseFurnitureItem.StoredOrientation).OrderBy(row => row.Slot).ToArray();
            if (placed.Length != Level4Rows.Length || !placed.Zip(Level4Rows).All(pair => Same(pair.First, pair.Second)))
                return;
            HouseFurnitureItem[] reseated =
            [
                .. rows.Where(row => row.Orientation == HouseFurnitureItem.StoredOrientation).Concat(Layout).OrderBy(row => row.Slot),
            ];
            if (repository.UpdateHouseFurniture(accountId, characterId, reseated) is null)
            {
                ConsoleLog.Warning($"House layout: character '{character.Name}' (ID {character.Id}) was not found for the Small House rows; " +
                    "it keeps its level-4 rows.");
                return;
            }
            ConsoleLog.Info($"House layout: character '{character.Name}' (ID {character.Id}) moves its five level-4 rows into the Small House.");
        }
        catch (Exception failure) when (failure is IOException or InvalidDataException or UnauthorizedAccessException or TimeoutException)
        {
            ConsoleLog.Warning($"House layout: the Small House rows of character {characterId} were not stored " +
                $"({failure.GetType().Name}: {failure.Message}); it keeps its level-4 rows.");
        }
    }

    private static bool Same(HouseFurnitureItem stored, HouseFurnitureItem expected) =>
        stored.Slot == expected.Slot && stored.TemplateId == expected.TemplateId && stored.Orientation == expected.Orientation &&
        stored.X == expected.X && stored.Y == expected.Y && stored.Z == expected.Z &&
        stored.WirePrefix is { } prefix && prefix.AsSpan().SequenceEqual(expected.WirePrefix);

    private static HouseFurnitureItem Row(byte slot, ushort template, byte orientation, ushort x, ushort z) =>
        new HouseFurnitureItem(slot, new byte[HouseFurnitureItem.WirePrefixLength], orientation, template, x, 0, z).Validate();
}
