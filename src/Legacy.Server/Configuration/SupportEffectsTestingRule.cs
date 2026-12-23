using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

[Flags]
[JsonConverter(typeof(JsonStringEnumConverter<SupportEffectsTestingRule>))]
public enum SupportEffectsTestingRule
{
    /// <summary>A win 3 (Novice 2), a loss or a draw 1 in every battle mode; Character Info's Honor row 0.</summary>
    Off = 0,

    /// <summary>The base Honor by battle mode.</summary>
    Table = 1,

    /// <summary>
    /// The Honor row of Character Info shows the Honor of the Arena and Melee records together; needs
    /// <see cref="CharacterInfoTestingRule.Gold"/>.
    /// </summary>
    Total = 2,
}

/// <summary>The configurations testing.supportEffects does not run with.</summary>
public static class SupportEffectsTestingRules
{
    private const SupportEffectsTestingRule Known = SupportEffectsTestingRule.Table | SupportEffectsTestingRule.Total;

    /// <summary>Whether <paramref name="rule"/> holds the defined flags only.</summary>
    public static bool Defined(SupportEffectsTestingRule rule) => (rule & ~Known) == 0;

    public static string Refusal(SupportEffectsTestingRule rule) =>
        $"testing.supportEffects must be off or a combination of table and total; the configuration gives {rule:D}.";

    public static void Validate(TestingOptions testing)
    {
        ArgumentNullException.ThrowIfNull(testing);
        var rule = testing.SupportEffects;
        if (!Defined(rule))
            throw new InvalidDataException(Refusal(rule));
        if (rule == SupportEffectsTestingRule.Off)
            return;
        if (testing.BattleRewards == BattleRewardsTestingRule.Retail)
            throw new InvalidDataException("testing.supportEffects does not run with testing.battleRewards retail: that rule gives a " +
                "battle's Honor itself, without a support item's factor; leave one of them off.");
        if (testing.Progression == ProgressionTestingRule.Retail)
            throw new InvalidDataException("testing.supportEffects does not run with testing.progression retail: there the progress " +
                "record keeps the Honor that Character Info shows; leave one of them off.");
        if ((rule & SupportEffectsTestingRule.Total) != 0 && testing.CharacterInfo != CharacterInfoTestingRule.Gold)
            throw new InvalidDataException("testing.supportEffects total needs testing.characterInfo gold: under empty the Character " +
                $"Info record is never filled, so the total would not show; the configuration gives {testing.CharacterInfo}.");
    }
}
