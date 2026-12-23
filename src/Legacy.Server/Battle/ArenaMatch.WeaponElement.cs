using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

/// <summary>The weapon's own element (<see cref="WeaponElementTestingRule"/>, <see cref="WeaponImbue"/>).</summary>
public sealed partial class ArenaMatch
{
    private static WeaponElementTestingRule _weaponElementRule = WeaponElementTestingRule.Off;

    /// <summary>The source <see cref="ElementOf"/> names for the weapon's own element.</summary>
    internal const string WeaponImbueSource = "weapon imbue";

    /// <summary>The rule of every match and bootstrap afterwards (set once at start); a value outside the enum is refused.</summary>
    public static void UseWeaponElementRule(WeaponElementTestingRule rule) =>
        _weaponElementRule = Enum.IsDefined(rule) ? rule : throw new InvalidDataException("testing.weaponElement must be off or on.");

    public static WeaponElementTestingRule WeaponElementRule => _weaponElementRule;

    internal static bool WeaponElementOn => _weaponElementRule == WeaponElementTestingRule.On;

    /// <summary>The start line of testing.weaponElement.</summary>
    public static string WeaponElementStartLine(WeaponElementTestingRule rule) =>
        $"Weapon element: {rule} (" + (rule == WeaponElementTestingRule.On
            ? "the element added to the battle's weapon copy goes into its Arena/Confront bootstrap record (wire 54 type, 55 level, " +
              "56 elemental blue bars, 290 type and level): the client shows the element variant of a weapon model that has one and " +
              "fires its element in 5 per level plus 1 per bar of 100 hits; a hit the client gave that element counts one element level, one more with an orb or base " +
              "of it; the launch freezes the element into the loadout, so a battle in the separate battle process carries it too"
            : "the bootstrap carries no weapon element") + ").";

    private sealed record ImbueEntry(ParticipantLoadout Loadout, WeaponImbue Imbue);

    private readonly ImbueEntry?[] _imbues = new ImbueEntry?[ArenaBattleCodec.RoleCount];

    /// <summary>The weapon element of a participant's frozen loadout (none without one).</summary>
    private WeaponImbue ImbueOf(int participant)
    {
        if ((uint)participant >= (uint)_imbues.Length || Find(participant)?.Loadout is not { } loadout)
            return WeaponImbue.None;
        var entry = _imbues[participant];
        if (entry is null || !ReferenceEquals(entry.Loadout, loadout))
            _imbues[participant] = entry = new ImbueEntry(loadout, WeaponImbue.Of(loadout));
        return entry.Imbue;
    }

    /// <summary>One level of <paramref name="element"/> when the attacker's weapon carries it (the callers check the rule).</summary>
    private int WeaponElementLevel(int attacker, int element) =>
        element is >= 1 and <= WeaponImbueTypes && ImbueOf(attacker).Type == element ? 1 : 0;

    private const int WeaponImbueTypes = 5;

    /// <summary>Attack Damage of one vorpal level when a vorpal imbue is the hit's only vorpal.</summary>
    internal const int ImbueVorpalPerLevel = 5;

    /// <summary>
    /// The vorpal minimum of a hit whose vorpal comes from the weapon alone (<see cref="WeaponImbueSource"/>): 5 per level (the imbue's
    /// one, Stream's one), 5 less per resisting gear piece, never below 0.
    /// </summary>
    internal static int ImbueVorpalMinimum(int level, int resisted) =>
        Math.Max(0, ImbueVorpalPerLevel * level - ImbueVorpalPerLevel * resisted);

    private (int Element, int Level, string Source)? WeaponImbueElement(int attacker) =>
        !(SpiritMovesOn && SpiritTransformed(attacker)) &&
        ImbueOf(attacker) is { Type: > 0 } imbue ? (imbue.Type, 0, WeaponImbueSource) : null;
}
