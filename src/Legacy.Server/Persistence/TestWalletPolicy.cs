using Legacy.Server.Configuration;
using Legacy.Server.Domain;

namespace Legacy.Server.Persistence;

public static class TestWalletPolicy
{
    /// <summary>
    /// The client's gold ceiling, 0x5F5E0FF: the Guild Vault withdraws at most 99 999 999 minus the gold held and its number field clamps
    /// to 0..99 999 999.
    /// </summary>
    public const long GoldWall = 99_999_999;

    public const long LegacyPointsWall = 10_000;

    private static volatile TestWalletTestingRule _rule = TestWalletTestingRule.Off;

    public static TestWalletTestingRule Rule => _rule;

    /// <summary>The test of the hooks: false under off.</summary>
    public static bool Full => _rule == TestWalletTestingRule.Full;

    public static void Use(TestWalletTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.testWallet must be off or full; the configuration gives {rule:D}.");
        _rule = rule;
    }

    /// <summary>The wallet as handed back under full.</summary>
    public static CharacterEconomy Read(CharacterEconomy saved)
    {
        ArgumentNullException.ThrowIfNull(saved);
        return saved.Gold >= GoldWall && saved.LegacyPoints >= LegacyPointsWall
            ? saved
            : saved with { Gold = Math.Max(saved.Gold, GoldWall), LegacyPoints = Math.Max(saved.LegacyPoints, LegacyPointsWall) };
    }

    public static string StartLine(TestWalletTestingRule rule) =>
        $"Test wallet: {rule} (" + (rule == TestWalletTestingRule.Full
            ? $"every read of a wallet gives at least {GoldWall} gold and {LegacyPointsWall} Legacy Points, the client's walls; " +
              "the panels show that and charge against it, the save holds it minus the price and the next read gives the walls " +
              "again; a saved value above a wall stays; a read writes nothing"
            : "the saved gold and Legacy Points") + ").";
}
