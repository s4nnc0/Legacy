using System.Collections.Concurrent;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game;

/// <summary>The Loom's colour of the worn gear on the character (<see cref="GearColoursTestingRule"/>).</summary>
public static class GearColours
{
    private sealed record Entry(DateTimeOffset CreatedAt, IReadOnlyDictionary<ushort, byte> Colours);

    private static GearColoursTestingRule _rule = GearColoursTestingRule.Off;
    private static readonly ConcurrentDictionary<int, Entry> Entries = new();
    private static volatile bool _fromStorage;

    public static GearColoursTestingRule Rule => _rule;

    /// <summary>The appearance carries the worn pieces' colours (testing.gearColours town).</summary>
    public static bool Active => _rule != GearColoursTestingRule.Off;

    /// <summary>The characters whose saved colours this process holds.</summary>
    public static int Characters => Entries.Count;

    public static void Use(GearColoursTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException("testing.gearColours must be off or town.");
        _rule = rule;
    }

    /// <summary>The start line of testing.gearColours (after <see cref="Warm"/>: it names the colours this process holds).</summary>
    public static string StartLine(GearColoursTestingRule rule) =>
        $"Gear colours: {rule} (" + (rule == GearColoursTestingRule.Off
            ? "every worn piece in its own colour"
            : "the appearance's colour selectors 12..16 (torso, head, arms, legs, cape) carry the House Loom's colour of each worn head, " +
              "torso, arms and legs piece in the town, the House, the rooms and a battle of this process (record wire 254..258); " +
              (_fromStorage
                  ? $"the saved colours of {Characters} character(s) held, read from the storage at the start"
                  : "no storage in this process: its battles keep colour 0 (the separate battle process)")) + ").";

    /// <summary>
    /// Every saved colour of <paramref name="repository"/> (the town's storage), replacing what this process held; none for a process
    /// without a storage (the separate battle process).
    /// </summary>
    public static void Warm(IGameRepository? repository)
    {
        Entries.Clear();
        _fromStorage = repository is not null;
        if (repository is null)
            return;
        IReadOnlyList<GearColourLine> colours;
        try
        {
            colours = GearDyeStore.Colours(repository);
        }
        catch (Exception failure) when (failure is IOException or InvalidDataException or TimeoutException or InvalidOperationException)
        {
            ConsoleLog.Warning($"Gear colours: the saved colours were not read ({failure.GetType().Name}); every piece shows its own colour " +
                "until it is dyed again.");
            return;
        }
        foreach (var character in colours.GroupBy(line => (line.CharacterId, line.CharacterCreatedAt)))
            Entries[character.Key.CharacterId] = new Entry(character.Key.CharacterCreatedAt,
                character.Where(line => line.Colour is > 0 and <= LoomDyeRules.MaximumColour)
                    .GroupBy(line => line.CatalogId).ToDictionary(group => group.Key, group => group.Last().Colour));
    }

    /// <summary>The colour of one piece after a dye, written through (0: the piece's own colour again).</summary>
    public static void Remember(int characterId, DateTimeOffset createdAt, ushort catalogId, byte colour)
    {
        if (colour > LoomDyeRules.MaximumColour)
            throw new ArgumentOutOfRangeException(nameof(colour));
        Entries.AddOrUpdate(characterId,
            _ => new Entry(createdAt, colour == 0 ? new Dictionary<ushort, byte>() : new Dictionary<ushort, byte> { [catalogId] = colour }),
            (_, entry) =>
            {
                var colours = entry.CreatedAt == createdAt ? new Dictionary<ushort, byte>(entry.Colours) : new Dictionary<ushort, byte>();
                if (colour == 0)
                    colours.Remove(catalogId);
                else
                    colours[catalogId] = colour;
                return new Entry(createdAt, colours);
            });
    }

    /// <summary>
    /// The five colour selectors of the appearance (bytes 12..16: torso, head, arms, legs, cape): each worn head, torso, arms and legs
    /// piece with a colour gets it.
    /// </summary>
    public static void Write(Span<byte> selectors, Character character)
    {
        ArgumentNullException.ThrowIfNull(character);
        if (selectors.Length != 5)
            throw new ArgumentException("The appearance has five colour selectors.", nameof(selectors));
        if (!Entries.TryGetValue(character.Id, out var entry) || entry.CreatedAt != character.CreatedAt || entry.Colours.Count == 0)
            return;
        ReadOnlySpan<ushort> worn = [character.TorsoEquipmentId, character.HeadEquipmentId, character.ArmsEquipmentId, character.LegsEquipmentId];
        for (var piece = 0; piece < worn.Length; piece++)
            if (worn[piece] != 0 && entry.Colours.TryGetValue(worn[piece], out var colour))
                selectors[piece] = colour;
    }
}
