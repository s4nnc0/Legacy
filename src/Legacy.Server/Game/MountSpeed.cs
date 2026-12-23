using Legacy.Server.Configuration;

namespace Legacy.Server.Game;

public static class MountSpeed
{
    /// <summary>The field of every answer under run, of the dismount (mode 0) and of a refusal (mode -1) under every rule.</summary>
    public const ushort RunField = 84;

    private static volatile MountSpeedTestingRule _rule = MountSpeedTestingRule.Run;

    /// <summary>The rule of every mount answer afterwards (testing.mountSpeed, set once at start in both roles).</summary>
    public static MountSpeedTestingRule Rule => _rule;

    /// <summary>Sets the rule; a value outside the enum is refused and the rule stays.</summary>
    public static void Use(MountSpeedTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.mountSpeed must be run, ride150 or ride180; the configuration gives {rule:D}.");
        _rule = rule;
    }

    /// <summary>The field of the mount (mode 1) under the rule: 84, 150 or 180.</summary>
    public static ushort MountField => FieldOf(Rule);

    /// <summary>The field of the mount (mode 1) under <paramref name="rule"/>.</summary>
    public static ushort FieldOf(MountSpeedTestingRule rule) => rule switch
    {
        MountSpeedTestingRule.Ride150 => 150,
        MountSpeedTestingRule.Ride180 => 180,
        _ => RunField,
    };

    /// <summary>The start line of testing.mountSpeed.</summary>
    public static string StartLine(MountSpeedTestingRule rule) =>
        $"Mount speed: {rule} (" + (rule switch
        {
            MountSpeedTestingRule.Ride150 => "682E field 150 when a player mounts, 84 when it dismounts or is refused",
            MountSpeedTestingRule.Ride180 => "682E field 180 when a player mounts, 84 when it dismounts or is refused",
            _ => "682E field 84, the run speed, in every answer",
        }) + ").";
}
