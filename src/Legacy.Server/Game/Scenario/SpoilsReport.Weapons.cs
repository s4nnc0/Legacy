using Legacy.Server.Battle;
using Legacy.Server.Domain;

namespace Legacy.Server.Game.Scenario;

/// <summary>"Weapons Acquired" of the House report.</summary>
public static partial class SpoilsReport
{
    /// <summary>The most weapons of a report.</summary>
    public const int MaximumWeapons = 16;

    public const int WeaponRecordLength = 15, WeaponsAt = 2763;

    /// <summary>The Acquire bytes of C2S 035F body[33 + i] (i &lt; 16) and the Armory discards body[49 + slot] (slot &lt; 72).</summary>
    public const int WeaponAcquireAt = 33, ArmoryDiscardAt = 49;

    /// <summary>The weapon table's rows the window takes.</summary>
    public const ushort WeaponTableRows = 558;

    /// <summary>The level of weapon <paramref name="catalogId"/>: (id − 1) mod 6 + 1.</summary>
    public static int LevelOf(ushort catalogId) => (catalogId - 1) % 6 + 1;

    /// <summary>The highest weapon level rank <paramref name="status"/> carries.</summary>
    public static int MaximumLevelOf(byte status) => status switch
    {
        <= 3 => 1,
        4 => 2,
        <= 6 => 3,
        <= 10 => 4,
        <= 12 => 5,
        _ => 6,
    };

    public static bool TakesWeapon(ushort catalogId, byte status, ClientWeaponCatalog weapons, out ClientWeaponDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(weapons);
        definition = null!;
        return catalogId is > 0 and < WeaponTableRows && ParticipantLoadout.IsPlayerWeapon(catalogId) &&
               LevelOf(catalogId) <= MaximumLevelOf(status) && weapons.TryGetReleased(catalogId, out definition);
    }

    public static IReadOnlyList<SpoilsWeapon> DrawnWeaponCopies(QuestBattleRecord record, byte status, ClientWeaponCatalog weapons)
    {
        ArgumentNullException.ThrowIfNull(record);
        var drawn = new List<SpoilsWeapon>();
        var ids = Keeps(record) ? record.Weapons ?? [] : [];
        var copies = record.WeaponCopies ?? [];
        for (var index = 0; index < ids.Count; index++)
        {
            if (drawn.Count == MaximumWeapons || !TakesWeapon(ids[index], status, weapons, out var definition))
                continue;
            var chosen = index < copies.Count && copies[index] is { } copy && copy.CatalogId == definition.CatalogId ? copy : WeaponCopy(definition);
            drawn.Add(new SpoilsWeapon(definition, chosen));
        }
        return drawn.AsReadOnly();
    }

    public static QuestBattleRecord WithWeapons(QuestBattleRecord record, ClientWeaponCatalog weapons, params ushort[] catalogIds)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(weapons);
        ArgumentNullException.ThrowIfNull(catalogIds);
        var copies = new List<WeaponInstance>(catalogIds.Length);
        foreach (var id in catalogIds)
        {
            if (!weapons.TryGetReleased(id, out var definition))
                break;
            copies.Add(WeaponCopy(definition));
        }
        return record with { Weapons = [.. catalogIds], WeaponCopies = copies.AsReadOnly() };
    }

    /// <summary>Vision Staff (catalog 97, Level 1).</summary>
    public const ushort VisionStaff = 97;

    public const byte DefaultEmblem1 = 3, DefaultEmblem6 = 2;

    /// <summary>
    /// The copy a weapon of the spoils becomes (with the placeholder instance id 1; the storage gives it its own), with the full Temper
    /// Durability, unlocked.
    /// </summary>
    public static WeaponInstance WeaponCopy(ClientWeaponDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (definition.CatalogId == VisionStaff)
            return new WeaponInstance(1, VisionStaff, 10)
            {
                AttackTemperAdjustment = 32, DamageTemperAdjustment = 22, DefenseTemperAdjustment = 18, LifeTemperAdjustment = 30,
                MusouTemperAdjustment = 20, DefenseTemperLevel = 1, MusouTemperLevel = 1, Emblem1Override = 3, Emblem6Override = 2,
                TemperDurability = WeaponInstance.MaximumDurability,
            }.Validate();
        var copy = WeaponInstance.CreateFresh(1, definition.CatalogId, definition.Rank) with
        {
            TemperDurability = WeaponInstance.MaximumDurability, Emblem1Override = DefaultEmblem1, Emblem6Override = DefaultEmblem6,
        };
        Span<byte> rises = stackalloc byte[5];
        if (BattleWeaponStats.TryGetRises(definition.CatalogId, rises))
            copy = copy with
            {
                AttackTemperAdjustment = rises[0], DamageTemperAdjustment = rises[1], DefenseTemperAdjustment = rises[2],
                LifeTemperAdjustment = rises[3], MusouTemperAdjustment = rises[4],
            };
        return copy.Validate();
    }

    public static byte[] WeaponRecord(ClientWeaponDefinition definition) => WeaponRecord(definition, WeaponCopy(definition));

    public static byte[] WeaponRecord(ClientWeaponDefinition definition, WeaponInstance copy)
    {
        var record = ArmoryWireCodec.BuildRecord(1, new ArmoryRosterEntry(WeaponUsageRule.Project(WeaponUpgradeValues.Project(copy)), definition));
        return record.AsSpan(1, WeaponRecordLength).ToArray();
    }

    public static IReadOnlyList<WeaponInstance> ArmorySlotsOf(Character character, ClientWeaponCatalog weapons)
    {
        ArgumentNullException.ThrowIfNull(character);
        ArgumentNullException.ThrowIfNull(weapons);
        var slots = new List<WeaponInstance>();
        foreach (var instance in character.Weapons.OrderBy(item => item.Id == character.EquippedWeaponInstanceId ? 0 : 1).ThenBy(item => item.Id))
        {
            if (slots.Count == FirstBattleReport.MaximumArmoryRecords)
                break;
            if (!weapons.TryGetReleased(instance.CatalogId, out var definition))
                continue;
            try
            {
                ArmoryWireCodec.BuildRecord(1, new ArmoryRosterEntry(WeaponUsageRule.Project(WeaponUpgradeValues.Project(instance)), definition));
            }
            catch (ArgumentException)
            {
                continue;
            }
            slots.Add(instance);
        }
        return slots.AsReadOnly();
    }
}

/// <summary>A weapon of the spoils: its catalog row and the copy it becomes.</summary>
public sealed record SpoilsWeapon(ClientWeaponDefinition Definition, WeaponInstance Copy);
