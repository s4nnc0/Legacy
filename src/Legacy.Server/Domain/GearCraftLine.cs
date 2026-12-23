namespace Legacy.Server.Domain;

/// <summary>
/// One gear piece's Loom work, as the client's 7-byte gear record carries it: the colour, the element and the elemental blue bars the
/// battle record carries.
/// </summary>
public sealed record GearCraftLine(ushort CatalogId, byte Colour, byte ElementType, byte ElementLevel, byte Bars)
{
    /// <summary>The highest colour.</summary>
    public const byte MaximumColour = 3;

    /// <summary>The element types 1..5: Fire, Ice, Vorpal, Wind, Lightning.</summary>
    public const byte MaximumElementType = 5;

    /// <summary>The highest element level.</summary>
    public const byte MaximumElementLevel = 5;

    /// <summary>The most elemental blue bars a piece holds.</summary>
    public const byte MaximumBars = 5;

    public GearCraftLine Validate()
    {
        if (CatalogId == 0)
            throw new InvalidDataException("A gear line needs a catalog id.");
        if (Colour > MaximumColour)
            throw new InvalidDataException($"A gear colour is 0..{MaximumColour}.");
        if (ElementLevel > MaximumElementLevel || ElementType > MaximumElementType || (ElementType == 0) != (ElementLevel == 0))
            throw new InvalidDataException($"A gear element is none, or a type 1..{MaximumElementType} at level 1..{MaximumElementLevel}.");
        if (Bars > MaximumBars)
            throw new InvalidDataException($"A gear piece holds at most {MaximumBars} elemental blue bars.");
        return this;
    }
}
