using Legacy.Server.Domain;
using Legacy.Server.Game;

namespace Legacy.Server.Battle;

/// <summary>One participant's equipment, frozen when its room launches.</summary>
public sealed record ParticipantLoadout(Character Character, ClientWeaponDefinition Weapon, ushort Life)
{
    public const ushort FallbackWeapon = CharacterDefaults.FirstBattleStarterWeaponCatalogId;

    /// <summary>The weapon copy chosen in Battle Preparations; 0 when the saved weapon or a loan is carried.</summary>
    public int WeaponInstanceId { get; init; }

    /// <summary>The weapon is lent for this battle only (<see cref="WeaponLoanPolicy"/>); the save never holds it.</summary>
    public bool IsLoan { get; init; }

    /// <summary>The special item chosen in Battle Preparations: bootstrap record wire 20.</summary>
    public ushort SpecialItemId { get; init; }

    /// <summary>The support item chosen in Battle Preparations (the room row only; the battle is not given it).</summary>
    public ushort SupportItemId { get; init; }

    /// <summary>The eleven world bytes after the weapon id (<see cref="WeaponTemperRecord"/>); zero unless testing.temper is on.</summary>
    public WeaponTemperRecord Temper { get; init; }

    /// <summary>
    /// What the worn gear adds (<see cref="GearStats"/>): bootstrap record wire 24..36; zero unless testing.gearStats is on.
    /// </summary>
    public GearStatLine Gear { get; init; }

    /// <summary>
    /// The worn pieces' element resistance (<see cref="GearResist"/>): record wire 57..71; none unless testing.gearResist is on.
    /// </summary>
    public GearResist Resist { get; init; } = GearResist.None;

    /// <summary>The lieutenant chosen in Battle Preparations: record flag 8 and wire 314..392; null for the generic one.</summary>
    public LieutenantEntry? Lieutenant { get; init; }

    /// <summary>
    /// Emblem 1 of the battle's weapon copy, 0..3 (Thrust, Crescent, Moon, Pierce): record wire 284; 0 unless testing.weaponEmblems froze
    /// it (<see cref="WeaponBattleCopy"/>).
    /// </summary>
    public byte Emblem1 { get; init; }

    /// <summary>Emblem 6 of the battle's weapon copy, 0..5 (also Fan, Eclipse): record wire 285; 0 unless frozen.</summary>
    public byte Emblem6 { get; init; }

    /// <summary>
    /// The element added to the battle's weapon copy (<see cref="WeaponImbue"/>): record wire 54..56 and 290, the hit's weapon element;
    /// null unless testing.weaponElement froze it.
    /// </summary>
    public WeaponImbue? WeaponElement { get; init; }

    /// <summary>
    /// The Loom colours of the worn torso, head, arms, legs and cape, 0..3 each: record wire 254..258; null unless testing.gearColours
    /// battle froze them (<see cref="BattleGearColours"/>).
    /// </summary>
    public byte[]? GearColours { get; init; }

    /// <summary>The mesh archives exist for bodies 0..3 of each sex (LoadData/0006/od/la/m00{gender + 2 × body}_*.bin).</summary>
    public const byte MaximumBodyType = 3;

    /// <summary>Weapon ids a player may carry.</summary>
    public static bool IsPlayerWeapon(ushort catalogId) =>
        catalogId is >= 1 and <= 306 or >= 313 and <= 366 || catalogId < _additions.Length && _additions[catalogId];

    private static volatile bool[] _additions = [];

    /// <summary>The weapons only the expanded client completes, from its own table 4: a row counts when it is released there.</summary>
    public static void UseTable(ClientWeaponCatalog weapons)
    {
        ArgumentNullException.ThrowIfNull(weapons);
        _additions = [.. Enumerable.Range(0, WeaponLoanPolicy.MaximumId + 1).Select(id => id > 0 &&
            WeaponLoanPolicy.IsAddition((id - 1) / 12 + 1, (id - 1) / 6 % 2) && weapons.TryGet((ushort)id, out var row) && row.IsReleased)];
    }

    /// <summary>The character's equipment at the launch; <paramref name="note"/> names what had to be replaced.</summary>
    public static ParticipantLoadout Freeze(Character character, ClientWeaponCatalog weapons, ClientGearCatalog gear,
        out string? note)
    {
        ArgumentNullException.ThrowIfNull(character);
        ArgumentNullException.ThrowIfNull(weapons);
        ArgumentNullException.ThrowIfNull(gear);
        var notes = new List<string>();
        var weaponId = character.WeaponId == 0 ? FallbackWeapon : character.WeaponId;
        if (!IsPlayerWeapon(weaponId) || !weapons.TryGet(weaponId, out var weapon))
        {
            notes.Add($"weapon {weaponId} is not a player weapon, {FallbackWeapon} instead");
            weaponId = FallbackWeapon;
            weapon = weapons.GetRequired(weaponId);
        }
        var worn = gear.IsEmpty ? character : Wearable(character, gear, notes);
        if (worn.BodyType > MaximumBodyType)
        {
            notes.Add($"body type {worn.BodyType} has no mesh archive, 0 instead");
            worn = worn with { BodyType = 0 };
        }
        note = notes.Count == 0 ? null : string.Join("; ", notes);
        return new ParticipantLoadout(worn with { WeaponId = weaponId }, weapon, ArenaBattleProtocol.LifeOf(weaponId));
    }

    /// <summary>Every garment the character cannot wear in its slot becomes 0, the client's default for the slot.</summary>
    private static Character Wearable(Character character, ClientGearCatalog gear, List<string> notes)
    {
        ushort Keep(ushort id, ClientGearCategory category)
        {
            if (id == 0 || gear.IsWearable(id, category, character.Gender))
                return id;
            notes.Add($"{category} {id} cannot be worn there by gender {character.Gender}, removed");
            return 0;
        }

        return character with
        {
            HeadEquipmentId = Keep(character.HeadEquipmentId, ClientGearCategory.Head),
            TorsoEquipmentId = Keep(character.TorsoEquipmentId, ClientGearCategory.Torso),
            ArmsEquipmentId = Keep(character.ArmsEquipmentId, ClientGearCategory.Arms),
            LegsEquipmentId = Keep(character.LegsEquipmentId, ClientGearCategory.Legs),
            CapeEquipmentId = Keep(character.CapeEquipmentId, ClientGearCategory.Cape),
        };
    }
}
