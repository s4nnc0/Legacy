namespace Legacy.Server.Domain;

public sealed record Character(
    int Id,
    int AccountId,
    string Name,
    short Origin,
    byte Gender,
    byte BodyType,
    short Face,
    short Hairstyle,
    byte Personality,
    short SkinColor,
    short HairColor,
    short EyeColor,
    ushort HeadEquipmentId,
    ushort TorsoEquipmentId,
    ushort ArmsEquipmentId,
    ushort LegsEquipmentId,
    ushort CapeEquipmentId,
    ushort WeaponId,
    byte ServerId,
    int SavedAt,
    DateTimeOffset CreatedAt,
    bool FirstBattleCompleted = false)
{
    /// <summary>Compatibility projection used by protocols that only expose the equipped weapon's catalog row.</summary>
    public IReadOnlyList<ushort> OwnedWeaponIds { get; init; } = Array.Empty<ushort>();

    /// <summary>Canonical inventory of independently upgradeable weapon copies.</summary>
    public IReadOnlyList<WeaponInstance> Weapons { get; init; } = Array.Empty<WeaponInstance>();

    /// <summary>Stable ID of the equipped entry in <see cref="Weapons"/>; zero means that the character has no weapon equipped.</summary>
    public int EquippedWeaponInstanceId { get; init; }

    /// <summary>Exact per-character House furniture roster.</summary>
    public IReadOnlyList<HouseFurnitureItem>? HouseFurniture { get; init; }

    /// <summary>
    /// Force chosen on the client's World Selection screen, as the client sends it at offset 0x21 of the 70-byte creation record.
    /// </summary>
    public byte Force { get; init; }
}

public sealed record CharacterAppearance(
    string Name,
    short Origin,
    byte Gender,
    byte BodyType,
    short Face,
    short Hairstyle,
    byte Personality,
    short SkinColor,
    short HairColor,
    short EyeColor)
{
    /// <summary>Force byte from the creation record.</summary>
    public byte Force { get; init; }
}
