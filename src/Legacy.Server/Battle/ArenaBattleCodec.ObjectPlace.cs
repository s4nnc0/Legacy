namespace Legacy.Server.Battle;

public static partial class ArenaBattleCodec
{
    /// <summary>The largest layout object and the largest coordinate the reader of S2C event 9 keeps.</summary>
    public const ushort LastPlacedObject = 0x2FF;
    public const ushort LastPlacedCoordinate = 0x9C3F;

    /// <summary>Where the movement angle of a C2S event 26 body starts, after x 14, z 14 and heading 9 (0x1FF: no movement).</summary>
    public const int MovementAngleOffset = 14 + 14 + 9;
    public const uint NoMovementAngle = 0x1FF;

    /// <summary>S2C event 9: object 10 (at most 0x2FF), x 16 and z 16 (at most 0x9C3F, half the world coordinate as in event 32).</summary>
    public static Events ObjectPlace(Events events, ushort objectId, ushort x, ushort z)
    {
        ArgumentNullException.ThrowIfNull(events);
        return objectId <= LastPlacedObject && x <= LastPlacedCoordinate && z <= LastPlacedCoordinate
            ? events.PutObjectPlace(objectId, x, z)
            : throw new ArgumentOutOfRangeException(nameof(objectId), $"event 9: object {objectId} at {x}/{z}");
    }

    public sealed partial class Events
    {
        /// <summary>The four fields of event 9, one at a time (no array for a lean relay list).</summary>
        internal Events PutObjectPlace(ushort objectId, ushort x, ushort z)
        {
            Put(9, 7).Put(objectId, 10).Put(x, 16).Put(z, 16);
            Count++;
            return this;
        }
    }
}
