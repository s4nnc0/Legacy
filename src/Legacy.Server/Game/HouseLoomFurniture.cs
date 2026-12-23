using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;
using Legacy.Server.World;

namespace Legacy.Server.Game;

/// <summary>The House's Masters Loom (<see cref="LoomFurnitureTestingRule"/>).</summary>
public static class HouseLoomFurniture
{
    private static LoomFurnitureTestingRule _rule = LoomFurnitureTestingRule.Off;

    public static LoomFurnitureTestingRule Rule => _rule;

    public static bool Active => _rule != LoomFurnitureTestingRule.Off;

    /// <summary>The Masters Loom's tier g: 10 under mastersAll, else the client's +8 (26:1168).</summary>
    public static byte MastersTier => _rule == LoomFurnitureTestingRule.MastersAll ? LoomRules.MastersAllTier : LoomRules.MastersTier;

    public static void Use(LoomFurnitureTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException("testing.loomFurniture must be off, masters or mastersAll.");
        _rule = rule;
    }

    /// <summary>The start line of testing.loomFurniture.</summary>
    public static string StartLine(LoomFurnitureTestingRule rule) =>
        $"Loom furniture: {rule} (" + (rule == LoomFurnitureTestingRule.Off
            ? "the House rows stay as they are"
            : "a character whose House holds no Loom, Hand Loom, Heavy Loom or Masters Loom is given one stored Masters Loom " +
              $"(template {LoomRules.MastersLoomTemplate}) in its first free slot on entering the House; the House editor's storage " +
              $"lists it and places it; its tier is " +
              (rule == LoomFurnitureTestingRule.MastersAll
                  ? $"{LoomRules.MastersAllTier}, every gear +level at the full rate"
                  : $"the client's +{LoomRules.MastersTier}")) + ").";

    /// <summary>
    /// <paramref name="rows"/> and one stored Masters Loom in the first free slot 0..254 (12 zero prefix bytes, orientation 0xFF, X, Y and
    /// Z 0), ordered by slot.
    /// </summary>
    internal static IReadOnlyList<HouseFurnitureItem>? WithMastersLoom(IReadOnlyList<HouseFurnitureItem> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Any(item => LoomRules.IsLoom(item.TemplateId)))
            return null;
        var taken = new bool[FurnitureStorageWireCodec.FurnitureSlotCount];
        foreach (var item in rows)
            if (item.Slot < taken.Length)
                taken[item.Slot] = true;
        var slot = Array.IndexOf(taken, false);
        if (slot < 0)
            return null;
        var loom = new HouseFurnitureItem((byte)slot, new byte[HouseFurnitureItem.WirePrefixLength],
            HouseFurnitureItem.StoredOrientation, LoomRules.MastersLoomTemplate, 0, 0, 0).Validate();
        return [.. rows.Append(loom).OrderBy(item => item.Slot)];
    }

    /// <summary>A House GameSync (the caller checks the rule) with no House editor open.</summary>
    internal static void Grant(IGameRepository repository, GameSessionContext session, Scene scene)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(scene);
        if (scene.Kind != SceneKind.House || session.FurnitureStorage.PhaseName != "Inactive")
            return;
        var character = repository.GetCharacter(session.AccountId, session.CharacterId);
        if (character is null || WithMastersLoom(HouseForgeFurniture.RowsOf(character, scene)) is not { } rows)
            return;
        var slot = rows.Single(item => item.TemplateId == LoomRules.MastersLoomTemplate).Slot;
        Character? saved;
        try
        {
            saved = repository.UpdateHouseFurniture(session.AccountId, session.CharacterId, rows);
        }
        catch (Exception failure) when (failure is IOException or InvalidDataException or UnauthorizedAccessException or TimeoutException)
        {
            ConsoleLog.Warning($"Game[{session.ConnectionId}] Loom furniture: the stored Masters Loom of character {session.CharacterId} " +
                $"was not saved ({failure.GetType().Name}: {failure.Message}); the next House entry tries again.");
            return;
        }
        if (saved is null)
        {
            ConsoleLog.Warning($"Game[{session.ConnectionId}] Loom furniture: character {session.CharacterId} was not found; no Masters Loom.");
            return;
        }
        ConsoleLog.Info($"Game[{session.ConnectionId}] Loom furniture: character {session.CharacterId} was given a stored Masters Loom " +
            $"(template {LoomRules.MastersLoomTemplate}) in House slot {slot}; {rows.Count} House row(s) saved.");
    }
}
