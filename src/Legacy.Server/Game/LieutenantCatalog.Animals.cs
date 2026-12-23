using Legacy.Server.Battle;
using Legacy.Server.Configuration;

namespace Legacy.Server.Game;

/// <summary>
/// <see cref="LieutenantChoiceTestingRule.House"/>: the House's animals as lieutenants (indexes 4..10 after the three human ones).
/// </summary>
public static partial class LieutenantCatalog
{
    public const byte FirstAnimalIndex = 4;
    public const byte AnimalLevel = 20, AnimalLife = 111, AnimalMusou = 177;

    private static readonly (byte Index, string Name, byte Type)[] Animals =
    [
        (4, "Tiger", 2),
        (5, "Wolf", 3),
        (6, "Bear", 4),
        (7, "Panda", 5),
        (8, "Fox", 6),
        (9, "Deer", 7),
        (10, "Elephant", 8),
    ];

    /// <summary>The records task 7 offers under the current rule.</summary>
    private static IReadOnlyList<(byte Index, string Name, byte Type)> Offered(bool animals = true) =>
        _rule == LieutenantChoiceTestingRule.House && animals ? [.. Entries, .. Animals] : Entries;

    public static ushort AnimalWeapon(byte type) => (ushort)(504 + type);

    private static LieutenantEntry? AnimalEntry(byte index) =>
        _rule != LieutenantChoiceTestingRule.House || Animals.FirstOrDefault(item => item.Index == index) is not { Name: not null } animal
            ? null
            : new LieutenantEntry(animal.Index, animal.Name, animal.Type, AnimalWeapon(animal.Type))
            {
                Level = AnimalLevel,
                MaxLife = AnimalLife,
                MaxMusou = AnimalMusou,
            };
}
