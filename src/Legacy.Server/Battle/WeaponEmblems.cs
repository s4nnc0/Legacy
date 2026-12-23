using Legacy.Server.Configuration;
using Legacy.Server.Domain;

namespace Legacy.Server.Battle;

public static class WeaponEmblems
{
    /// <summary>Participant record wire 284 and 285.</summary>
    public const int Emblem1Offset = 284, Emblem6Offset = 285;

    /// <summary>Emblem 1 options 0..3 and Emblem 6 options 0..5 of Modify ▸ Emblem (18:611..620).</summary>
    public const byte MaximumEmblem1 = 3, MaximumEmblem6 = 5;

    private static WeaponEmblemsTestingRule _rule = WeaponEmblemsTestingRule.Off;

    /// <summary>The rule of every launch and bootstrap afterwards (set once at start); a value outside the enum is refused.</summary>
    public static void Use(WeaponEmblemsTestingRule rule) =>
        _rule = Enum.IsDefined(rule) ? rule : throw new ArgumentOutOfRangeException(nameof(rule), rule, "testing.weaponEmblems must be off or on.");

    public static WeaponEmblemsTestingRule Rule => _rule;

    public static bool On => _rule == WeaponEmblemsTestingRule.On;

    /// <summary>The rule's start line.</summary>
    public static string StartLine(WeaponEmblemsTestingRule rule) => $"Weapon emblems: {rule} (" + (rule == WeaponEmblemsTestingRule.On
        ? "the battle's weapon copy, the one chosen in Battle Preparations else the equipped one, gives its Emblem 1 (Thrust, " +
          "Crescent, Moon, Pierce) and Emblem 6 (also Fan, Eclipse) to its Arena/Confront bootstrap record (wire 284, 285), so C1 " +
          "and C6 are the variants the copy's emblems choose; a loan is Thrust and Thrust; the launch freezes them into the " +
          "loadout, so a battle in the separate battle process carries them too; Campaign and the tutorial keep Thrust"
        : "every bootstrap record carries Emblem 1 and Emblem 6 Thrust (wire 284, 285 = 0)") + ").";

    /// <summary>Emblem 1 of a copy for the battle: its value 0..3, else 0 (also without a copy).</summary>
    public static byte Emblem1Of(WeaponInstance? copy) => copy is { Emblem1Override: <= MaximumEmblem1 } ? copy.Emblem1Override : (byte)0;

    /// <summary>Emblem 6 of a copy for the battle: its value 0..5, else 0 (also without a copy).</summary>
    public static byte Emblem6Of(WeaponInstance? copy) => copy is { Emblem6Override: <= MaximumEmblem6 } ? copy.Emblem6Override : (byte)0;

    /// <summary>Wire 284 and 285 of a participant record from its loadout; 0 for a value out of range or no loadout.</summary>
    public static void WriteWire(Span<byte> record, ParticipantLoadout? loadout)
    {
        if (record.Length <= Emblem6Offset)
            throw new ArgumentException("A participant record holds wire 0..392.", nameof(record));
        record[Emblem1Offset] = loadout is { Emblem1: <= MaximumEmblem1 } ? loadout.Emblem1 : (byte)0;
        record[Emblem6Offset] = loadout is { Emblem6: <= MaximumEmblem6 } ? loadout.Emblem6 : (byte)0;
    }

    /// <summary>The names of the emblems (18:611..620): Emblem 1 0..3, Emblem 6 0..5.</summary>
    public static string NameOf(byte emblem) => emblem switch
    {
        0 => "Thrust",
        1 => "Crescent",
        2 => "Moon",
        3 => "Pierce",
        4 => "Fan",
        5 => "Eclipse",
        _ => $"#{emblem}",
    };
}
