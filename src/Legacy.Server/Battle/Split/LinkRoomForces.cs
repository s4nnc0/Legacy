namespace Legacy.Server.Battle.Split;

public static class LinkRoomForces
{
    public const int Length = 2;

    public static byte[] ToLink((byte First, byte Second) forces) => [forces.First, forces.Second];

    /// <summary>The two Forces; <see cref="InvalidDataException"/> for any other length.</summary>
    public static (byte First, byte Second) ToForces(byte[] link)
    {
        ArgumentNullException.ThrowIfNull(link);
        if (link.Length != Length)
            throw new InvalidDataException($"The link's room Forces are {link.Length} bytes, not {Length}.");
        return (link[0], link[1]);
    }

    /// <summary>The refusal of a CreateMatch whose room Forces are not two bytes; null when absent or two.</summary>
    public static string? Refusal(LinkRules rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        return rules.RoomForces is null || rules.RoomForces.Length == Length ? null : $"Rules.RoomForces: {rules.RoomForces.Length} bytes ({Length})";
    }
}
