using Legacy.Server.Battle;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;
using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

/// <summary>
/// The Recipe page of Main Commands behind <see cref="CookingTestingRule"/>: Info ▸ Personal ▸ Recipe, C2S 0A 0B task 489.
/// </summary>
public static class Cooking
{
    public const ushort RecipeTask = 489;

    /// <summary>The rows the client has places for.</summary>
    public const int MaximumMaterials = 110;

    /// <summary>The bytes of the recipes a character knows.</summary>
    public const int RecipeBytes = 16;

    private static readonly byte[] StarterRecipes = [1, 2, 3];

    private static volatile CookingTestingRule _rule = CookingTestingRule.Off;

    public static CookingTestingRule Rule => _rule;

    /// <summary>The test of the hook: false under off.</summary>
    public static bool On => _rule != CookingTestingRule.Off;

    public static void Use(CookingTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.cooking must be off or recipes; the configuration gives {rule:D}.");
        _rule = rule;
    }

    /// <summary>The start line of testing.cooking (after the client's recipes are read).</summary>
    public static string StartLine() => $"Cooking: {_rule} (" + (!On
        ? "Main Commands Recipe 489 refused 0xFFFF1514"
        : !CookingRules.Loaded
            ? $"Main Commands Recipe 489 refused 0xFFFF1514: {CookingRules.Problem}"
            : $"Main Commands Recipe 489: the recipes {string.Join(", ", StarterRecipes)} for every character and what it holds of the " +
              $"{CookingRules.Materials.Count} cooking materials, its Ore and gold; nothing is stored") + ").";

    /// <summary>The recipe page of the session's character; false leaves the row to its refusal.</summary>
    public static bool TryRecipes(GameSessionContext session, int sequence, IGameRepository repository, out GameProtocolResult result)
    {
        ArgumentNullException.ThrowIfNull(session);
        result = GameProtocolResult.None;
        if (!CookingRules.Loaded || repository is not ICharacterEconomyRepository economies)
            return false;
        CharacterEconomy? economy;
        try
        {
            economy = economies.GetEconomy(session.AccountId, session.CharacterId);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or TimeoutException or InvalidDataException)
        {
            ConsoleLog.Warning($"Game[{session.ConnectionId}] Main Commands: Recipe without the character's items ({failure.GetType().Name}); refused.");
            return false;
        }
        if (economy is null)
            return false;
        var packet = BuildRecipes(sequence, StarterRecipes, economy, out var materials);
        ConsoleLog.Info($"Game[{session.ConnectionId}] Main Commands: Recipe, {StarterRecipes.Length} recipes, {materials} material(s) held.");
        result = GameProtocolResult.One(packet);
        return true;
    }

    /// <summary>
    /// S2C 0A 0B of task 489: the known <paramref name="recipes"/>, the held materials by rising id, the Ore and the gold.
    /// </summary>
    internal static byte[] BuildRecipes(int sequence, IReadOnlyList<byte> recipes, CharacterEconomy economy, out int materials)
    {
        ArgumentNullException.ThrowIfNull(recipes);
        ArgumentNullException.ThrowIfNull(economy);
        var known = new byte[RecipeBytes];
        foreach (var recipe in recipes)
            known[recipe >> 3] |= (byte)(1 << (recipe & 7));
        var held = economy.Items.Where(item => item is { Quantity: > 0 } && CookingRules.Materials.Contains(item.ItemId))
            .OrderBy(item => item.ItemId).Take(MaximumMaterials).ToArray();
        materials = held.Length;
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, GameOpcode.SceneTaskData);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        writer.WriteUInt16(RecipeTask);
        writer.WriteBytes(known);
        writer.WriteUInt16((ushort)held.Length);
        foreach (var item in held)
        {
            writer.WriteUInt16(item.ItemId);
            writer.WriteByte((byte)Math.Min(item.Quantity, byte.MaxValue));
        }
        writer.WriteByte(OreSupply.Infinite ? OreSupply.Held : (byte)Math.Clamp(economy.QuantityOf(ForgeRules.Ore), 0, byte.MaxValue));
        writer.WriteUInt32((uint)Math.Clamp(economy.Gold, 0, CharacterEconomy.MaximumGold));
        return writer.ToArray();
    }
}
