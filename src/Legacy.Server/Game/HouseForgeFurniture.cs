using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;
using Legacy.Server.World;

namespace Legacy.Server.Game;

/// <summary>The House's Large Forge (<see cref="ForgeFurnitureTestingRule"/>).</summary>
public static class HouseForgeFurniture
{
    private static ForgeFurnitureTestingRule _rule = ForgeFurnitureTestingRule.Off;

    public static ForgeFurnitureTestingRule Rule => _rule;

    public static bool Active => _rule == ForgeFurnitureTestingRule.Large;

    public static void Use(ForgeFurnitureTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException("testing.forgeFurniture must be off or large.");
        _rule = rule;
    }

    /// <summary>The start line of testing.forgeFurniture.</summary>
    public static string StartLine(ForgeFurnitureTestingRule rule) =>
        $"Forge furniture: {rule} (" + (rule == ForgeFurnitureTestingRule.Large
            ? $"a character whose House holds no Forge, Heavy Forge, Large Forge or Masters Forge is given one stored Large Forge " +
              $"(template {ForgeRules.LargeForgeTemplate}) in its first free slot on entering the House; the House editor's " +
              "storage lists it and places it"
            : "the House rows stay as they are") + ").";

    /// <summary>
    /// The rows the House shows: the saved ones, else the scene's starter roster with 12 zero prefix bytes (the rows the House transition
    /// carries for a character without saved furniture).
    /// </summary>
    internal static IReadOnlyList<HouseFurnitureItem> RowsOf(Character character, Scene scene)
    {
        ArgumentNullException.ThrowIfNull(character);
        ArgumentNullException.ThrowIfNull(scene);
        return character.HouseFurniture ?? scene.Objects.OrderBy(item => item.Slot)
            .Select(item => new HouseFurnitureItem(item.Slot, new byte[HouseFurnitureItem.WirePrefixLength], item.Orientation,
                item.TemplateId, item.X, item.Y, item.Z))
            .ToArray();
    }

    /// <summary>
    /// <paramref name="rows"/> and one stored Large Forge in the first free slot 0..254 (12 zero prefix bytes, orientation 0xFF, X, Y and Z
    /// 0), ordered by slot.
    /// </summary>
    internal static IReadOnlyList<HouseFurnitureItem>? WithLargeForge(IReadOnlyList<HouseFurnitureItem> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Any(item => ForgeRules.TierOf(item.TemplateId) != 0))
            return null;
        var taken = new bool[FurnitureStorageWireCodec.FurnitureSlotCount];
        foreach (var item in rows)
            if (item.Slot < taken.Length)
                taken[item.Slot] = true;
        var slot = Array.IndexOf(taken, false);
        if (slot < 0)
            return null;
        var forge = new HouseFurnitureItem((byte)slot, new byte[HouseFurnitureItem.WirePrefixLength],
            HouseFurnitureItem.StoredOrientation, ForgeRules.LargeForgeTemplate, 0, 0, 0).Validate();
        return [.. rows.Append(forge).OrderBy(item => item.Slot)];
    }

    /// <summary>A House GameSync (03:0A of the House in effect; the caller checks the rule) with no House editor open.</summary>
    internal static void Grant(IGameRepository repository, GameSessionContext session, Scene scene)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(scene);
        if (scene.Kind != SceneKind.House || session.FurnitureStorage.PhaseName != "Inactive")
            return;
        var character = repository.GetCharacter(session.AccountId, session.CharacterId);
        if (character is null || WithLargeForge(RowsOf(character, scene)) is not { } rows)
            return;
        var slot = rows.Single(item => item.TemplateId == ForgeRules.LargeForgeTemplate).Slot;
        Character? saved;
        try
        {
            saved = repository.UpdateHouseFurniture(session.AccountId, session.CharacterId, rows);
        }
        catch (Exception failure) when (failure is IOException or InvalidDataException or UnauthorizedAccessException or TimeoutException)
        {
            ConsoleLog.Warning($"Game[{session.ConnectionId}] Forge furniture: the stored Large Forge of character {session.CharacterId} " +
                $"was not saved ({failure.GetType().Name}: {failure.Message}); the next House entry tries again.");
            return;
        }
        if (saved is null)
        {
            ConsoleLog.Warning($"Game[{session.ConnectionId}] Forge furniture: character {session.CharacterId} was not found; no Large Forge.");
            return;
        }
        ConsoleLog.Info($"Game[{session.ConnectionId}] Forge furniture: character {session.CharacterId} was given a stored Large Forge " +
            $"(template {ForgeRules.LargeForgeTemplate}) in House slot {slot}; {rows.Count} House row(s) saved.");
    }
}
