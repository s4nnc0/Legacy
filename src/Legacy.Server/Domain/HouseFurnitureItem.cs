namespace Legacy.Server.Domain;

/// <summary>One owned House furniture row.</summary>
public sealed record HouseFurnitureItem(
    byte Slot,
    byte[] WirePrefix,
    byte Orientation,
    ushort TemplateId,
    ushort X,
    ushort Y,
    ushort Z)
{
    public const int WirePrefixLength = 12;
    public const byte StoredOrientation = byte.MaxValue;

    public HouseFurnitureItem Validate()
    {
        if (Slot == byte.MaxValue)
            throw new InvalidDataException("Furniture slot 255 is reserved.");
        if (WirePrefix is null || WirePrefix.Length != WirePrefixLength)
        {
            throw new InvalidDataException(
                $"Furniture wire metadata must contain {WirePrefixLength} bytes.");
        }
        if (TemplateId == 0)
            throw new InvalidDataException("Furniture template zero is invalid.");
        if (Orientation != StoredOrientation &&
            (Orientation > 3 || X == 0 && Z == 0))
        {
            throw new InvalidDataException(
                "Placed furniture requires orientation 0..3 and a nonzero X or Z coordinate.");
        }
        return this;
    }

    public HouseFurnitureItem Snapshot()
        => Validate() with { WirePrefix = WirePrefix.ToArray() };
}
