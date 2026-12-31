using System.Text.Json.Serialization;

namespace Legacy.Server.Domain;

/// <summary>Persistent, per-copy state for one owned weapon.</summary>
public sealed record WeaponInstance : IJsonOnDeserialized
{
    public const byte MaximumUsedModificationPoints = 5;
    public const byte MaximumTemperLevelPerStat = 5;
    public const byte MaximumSpecialUpgradePerStat = 4;
    public const byte MaximumElementType = 5;
    public const byte MaximumElementLevel = 5;
    public const byte MaximumElementalSpecialUpgradeBars = 5;
    public const byte MaximumChiLevel = 3;
    public const byte MaximumChiType = 3;
    public const byte MaximumChiSpeedBonus = 5;
    public const byte MaximumDurability = 100;
    public const byte MaximumStoredChiProgress = 100;
    public const byte KnownEmblemModificationFlagsMask = 0b0000_0111;

    public int Id { get; init; }
    public ushort CatalogId { get; init; }

    /// <summary>The client's unsigned 0..255 weapon-usage counter.</summary>
    public byte Usage { get; init; }

    // These five unsigned values are distinct from both the temper levels and the signed increase-value deltas.
    public byte AttackTemperAdjustment { get; init; }
    public byte DamageTemperAdjustment { get; init; }
    public byte DefenseTemperAdjustment { get; init; }
    public byte LifeTemperAdjustment { get; init; }
    public byte MusouTemperAdjustment { get; init; }

    /// <summary>Total temper points the weapon can hold after any capacity modifications.</summary>
    public byte MaximumTemperCapacity { get; init; }

    public byte AttackTemperLevel { get; init; }
    public byte DamageTemperLevel { get; init; }
    public byte DefenseTemperLevel { get; init; }
    public byte LifeTemperLevel { get; init; }
    public byte MusouTemperLevel { get; init; }

    /// <summary>Zero means to use the weapon catalog's default Emblem 1.</summary>
    public byte Emblem1Override { get; init; }

    /// <summary>Zero means to use the weapon catalog's default Emblem 6.</summary>
    public byte Emblem6Override { get; init; }

    // Signed per-copy deltas applied directly to the catalog's seven base values.
    public sbyte AttackBaseValueDelta { get; init; }
    public sbyte DamageBaseValueDelta { get; init; }
    public sbyte DefenseBaseValueDelta { get; init; }
    public sbyte LifeBaseValueDelta { get; init; }
    public sbyte MusouBaseValueDelta { get; init; }
    public sbyte SpeedBaseValueDelta { get; init; }
    public sbyte JumpAbilityBaseValueDelta { get; init; }

    // Signed per-copy deltas for the five temper increase values.
    public sbyte AttackIncreaseValueDelta { get; init; }
    public sbyte DamageIncreaseValueDelta { get; init; }
    public sbyte DefenseIncreaseValueDelta { get; init; }
    public sbyte LifeIncreaseValueDelta { get; init; }
    public sbyte MusouIncreaseValueDelta { get; init; }

    /// <summary>Raw, known three-bit field associated with modified emblems.</summary>
    public byte EmblemModificationFlags { get; init; }

    public byte UsedModificationPoints { get; init; }

    public byte AttackSpecialUpgrade { get; init; }
    public byte DamageSpecialUpgrade { get; init; }
    public byte DefenseSpecialUpgrade { get; init; }
    public byte LifeSpecialUpgrade { get; init; }
    public byte MusouSpecialUpgrade { get; init; }

    public byte TemperDurability { get; init; }

    public bool IsLocked { get; init; }

    public byte ElementType { get; init; }
    public byte ElementLevel { get; init; }
    public byte ElementalSpecialUpgradeBars { get; init; }
    public byte ElementalDurability { get; init; }

    public byte ChiLevel { get; init; }
    public byte ChiType { get; init; }
    public byte StoredChiProgress { get; init; }

    public byte ReservedC8 { get; init; }
    [JsonIgnore]
    public bool ChiDegraded => ReservedC8 != 0;
    public byte ReservedC9 { get; init; }
    [JsonIgnore]
    public byte ChiSpeedBonus => ReservedC9;
    public byte ReservedC11 { get; init; }

    [JsonIgnore]
    public int UsedTemperPoints =>
        TemperCost(AttackTemperLevel) +
        TemperCost(DamageTemperLevel) +
        TemperCost(DefenseTemperLevel) +
        TemperCost(LifeTemperLevel) +
        TemperCost(MusouTemperLevel);

    [JsonIgnore]
    public int EarnedModificationPoints => Usage / 51;

    [JsonIgnore]
    public int RemainingTemperCapacity => MaximumTemperCapacity - UsedTemperPoints;

    [JsonIgnore]
    public bool IsUnlocked => !IsLocked;

    public WeaponInstance(int id, ushort catalogId, byte maximumTemperCapacity)
    {
        if (id <= 0)
            throw new ArgumentOutOfRangeException(nameof(id), "A weapon-instance ID must be positive.");
        if (catalogId == 0)
            throw new ArgumentOutOfRangeException(nameof(catalogId), "A weapon catalog ID must be nonzero.");
        if (maximumTemperCapacity == 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maximumTemperCapacity),
                "A weapon must have a nonzero temper capacity.");
        }

        Id = id;
        CatalogId = catalogId;
        MaximumTemperCapacity = maximumTemperCapacity;
    }

    /// <summary>Creates an unmodified, unlocked weapon with the retail rank-based temper capacity.</summary>
    public static WeaponInstance CreateFresh(int id, ushort catalogId, byte catalogRank)
    {
        var maximumTemperCapacity = GetBaseMaximumTemperCapacity(catalogRank);
        return new WeaponInstance(id, catalogId, maximumTemperCapacity).Validate();
    }

    /// <summary>The client catalog stores ranks zero-based while the UI displays levels one through six.</summary>
    public static byte GetBaseMaximumTemperCapacity(byte catalogRank) => catalogRank switch
    {
        0 => 12,
        1 => 16,
        2 => 20,
        3 or 4 or 5 => 24,
        _ => throw new ArgumentOutOfRangeException(
            nameof(catalogRank),
            catalogRank,
            "Client weapon rank must be in the inclusive range 0..5.")
    };

    /// <summary>Checks the cross-field and packed-wire invariants.</summary>
    public WeaponInstance Validate()
    {
        if (Id <= 0)
            throw new InvalidDataException("A weapon-instance ID must be positive.");
        if (CatalogId == 0)
            throw new InvalidDataException("A weapon catalog ID must be nonzero.");
        if (MaximumTemperCapacity == 0)
            throw new InvalidDataException("A weapon must have a nonzero temper capacity.");

        ValidateAtMost(AttackTemperLevel, MaximumTemperLevelPerStat, nameof(AttackTemperLevel));
        ValidateAtMost(DamageTemperLevel, MaximumTemperLevelPerStat, nameof(DamageTemperLevel));
        ValidateAtMost(DefenseTemperLevel, MaximumTemperLevelPerStat, nameof(DefenseTemperLevel));
        ValidateAtMost(LifeTemperLevel, MaximumTemperLevelPerStat, nameof(LifeTemperLevel));
        ValidateAtMost(MusouTemperLevel, MaximumTemperLevelPerStat, nameof(MusouTemperLevel));
        if (UsedTemperPoints > MaximumTemperCapacity)
        {
            throw new InvalidDataException(
                $"Weapon {Id} uses {UsedTemperPoints} temper points but its capacity is " +
                $"{MaximumTemperCapacity}.");
        }

        if ((EmblemModificationFlags & ~KnownEmblemModificationFlagsMask) != 0)
        {
            throw new InvalidDataException(
                $"Weapon {Id} has unsupported emblem-modification flags " +
                $"0x{EmblemModificationFlags:X2}.");
        }

        ValidateAtMost(
            UsedModificationPoints,
            MaximumUsedModificationPoints,
            nameof(UsedModificationPoints));
        if (UsedModificationPoints > EarnedModificationPoints)
        {
            throw new InvalidDataException(
                $"Weapon {Id} uses {UsedModificationPoints} modification points but has earned " +
                $"only {EarnedModificationPoints} from usage {Usage}.");
        }
        ValidateAtMost(
            AttackSpecialUpgrade,
            MaximumSpecialUpgradePerStat,
            nameof(AttackSpecialUpgrade));
        ValidateAtMost(
            DamageSpecialUpgrade,
            MaximumSpecialUpgradePerStat,
            nameof(DamageSpecialUpgrade));
        ValidateAtMost(
            DefenseSpecialUpgrade,
            MaximumSpecialUpgradePerStat,
            nameof(DefenseSpecialUpgrade));
        ValidateAtMost(
            LifeSpecialUpgrade,
            MaximumSpecialUpgradePerStat,
            nameof(LifeSpecialUpgrade));
        ValidateAtMost(
            MusouSpecialUpgrade,
            MaximumSpecialUpgradePerStat,
            nameof(MusouSpecialUpgrade));

        ValidateAtMost(TemperDurability, MaximumDurability, nameof(TemperDurability));
        ValidateAtMost(ElementType, MaximumElementType, nameof(ElementType));
        ValidateAtMost(ElementLevel, MaximumElementLevel, nameof(ElementLevel));
        ValidateAtMost(
            ElementalSpecialUpgradeBars,
            MaximumElementalSpecialUpgradeBars,
            nameof(ElementalSpecialUpgradeBars));
        ValidateAtMost(ElementalDurability, MaximumDurability, nameof(ElementalDurability));
        ValidateAtMost(ChiLevel, MaximumChiLevel, nameof(ChiLevel));
        ValidateAtMost(ChiType, MaximumChiType, nameof(ChiType));
        ValidateAtMost(StoredChiProgress, MaximumStoredChiProgress, nameof(StoredChiProgress));

        ValidateAtMost(ReservedC8, 1, nameof(ReservedC8));
        if (ChiDegraded && (ChiLevel == 0 || ChiType == 0))
            throw new InvalidDataException($"Weapon {Id} has degraded Chi without active Chi.");
        ValidateAtMost(ReservedC9, MaximumChiSpeedBonus, nameof(ReservedC9));
        ValidateReservedByte(ReservedC11, nameof(ReservedC11));
        return this;
    }

    void IJsonOnDeserialized.OnDeserialized() => Validate();

    private void ValidateAtMost(byte value, byte maximum, string propertyName)
    {
        if (value > maximum)
        {
            throw new InvalidDataException(
                $"Weapon {Id} has {propertyName}={value}; the maximum is {maximum}.");
        }
    }

    private void ValidateReservedByte(byte value, string propertyName)
    {
        if (value != 0)
        {
            throw new InvalidDataException(
                $"Weapon {Id} has nonzero reserved field {propertyName}=0x{value:X2}.");
        }
    }

    private static int TemperCost(byte level) => level * (level + 1) / 2;
}
