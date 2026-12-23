using Legacy.Server.Configuration;

namespace Legacy.Server.Game;

/// <summary><see cref="TellSoundTestingRule"/>: the opcode of a tell's line.</summary>
public static class TellSound
{
    /// <summary>The tell with a sound.</summary>
    public const ushort Heard = 0x6A06;

    private static volatile TellSoundTestingRule _rule = TellSoundTestingRule.Off;

    /// <summary>The rule set at the start.</summary>
    public static TellSoundTestingRule Rule => _rule;

    /// <summary>Sets the rule; a value outside the enum is refused and the rule stays.</summary>
    public static void Use(TellSoundTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.tellSound must be off or retail; the configuration gives {rule:D}.");
        _rule = rule;
    }

    /// <summary>The opcode of a 6A06 / 6A08 packet of <paramref name="kind"/>: 6A06 for a line under retail, else 6A08.</summary>
    public static ushort Opcode(ushort kind) =>
        _rule == TellSoundTestingRule.Retail && kind == TownChat.TellLine ? Heard : TownChat.TellHeard;

    /// <summary>The start line of testing.tellSound.</summary>
    public static string StartLine() => $"Tell sound: {_rule} (" + (_rule == TellSoundTestingRule.Retail
        ? "a tell reaches its character as 6A06, the line with the sound 0x10; the answers to the teller stay 6A08)."
        : "a tell reaches its character as 6A08, the line without a sound).");
}
