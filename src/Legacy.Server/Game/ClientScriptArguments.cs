using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

/// <summary>Builds the optional argument block of the client-script start packet.</summary>
public static class ClientScriptArguments
{
    private const byte IntegerTag = 3;
    private const byte EntityTag = 1;
    public const int MaximumSlot = 9;

    public static byte[] EncodeInteger(int value)
    {
        var negative = value < 0;
        var magnitude = (uint)(negative ? -(long)value : value);
        var first = (byte)(((magnitude & 0x3F) << 1) | (negative ? 1u : 0u));
        magnitude >>= 6;
        if (magnitude == 0)
            return [first];

        var bytes = new List<byte> { (byte)(first | 0x80) };
        while (magnitude != 0)
        {
            var part = (byte)(magnitude & 0x7F);
            magnitude >>= 7;
            bytes.Add(magnitude != 0 ? (byte)(part | 0x80) : part);
        }
        return [.. bytes];
    }

    public static byte[] EncodeUnsigned(uint value)
    {
        var bytes = new List<byte>();
        do
        {
            var part = (byte)(value & 0x7F);
            value >>= 7;
            bytes.Add(value != 0 ? (byte)(part | 0x80) : part);
        }
        while (value != 0);
        return [.. bytes];
    }

    /// <summary>One entity-handle parameter.</summary>
    public static byte[] BuildEntity(int slot, int handle)
    {
        if (slot is < 0 or > MaximumSlot)
            throw new ArgumentOutOfRangeException(nameof(slot));
        var cls = (byte)((uint)handle >> 24);
        if (cls == 1)
            throw new ArgumentOutOfRangeException(nameof(handle), "Class 1 handles take a different encoding.");
        var bytes = new List<byte> { (byte)((slot << 4) | EntityTag), cls };
        bytes.AddRange(EncodeUnsigned((uint)handle & 0xFFFFFF));
        return [.. bytes];
    }

    /// <summary>A script-start packet carrying one entity-handle parameter.</summary>
    public static byte[] BuildStartWithEntity(int selector, int slot, int handle)
    {
        if (selector <= 0)
            throw new ArgumentOutOfRangeException(nameof(selector));
        var block = BuildEntity(slot, handle);
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16((ushort)GameOpcode.StartClientScript);
        writer.WriteInt32(selector);
        writer.WriteUInt16(checked((ushort)block.Length));
        writer.WriteBytes(block);
        return writer.ToArray();
    }

    /// <summary>The tag stream for a set of integer parameters.</summary>
    public static byte[] BuildBlock(IReadOnlyList<(int Slot, int Value)> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        var bytes = new List<byte>();
        foreach (var (slot, value) in arguments)
        {
            if (slot is < 0 or > MaximumSlot)
                throw new ArgumentOutOfRangeException(nameof(arguments));
            bytes.Add((byte)((slot << 4) | IntegerTag));
            bytes.AddRange(EncodeInteger(value));
        }
        return [.. bytes];
    }

    /// <summary>A script-start packet carrying integer parameters.</summary>
    public static byte[] BuildStart(int selector, IReadOnlyList<(int Slot, int Value)> arguments)
    {
        if (selector <= 0)
            throw new ArgumentOutOfRangeException(nameof(selector));
        var block = BuildBlock(arguments);
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16((ushort)GameOpcode.StartClientScript);
        writer.WriteInt32(selector);
        writer.WriteUInt16(checked((ushort)block.Length));
        writer.WriteBytes(block);
        return writer.ToArray();
    }

    /// <summary>Which parameter slot receives the interacting actor's handle.</summary>
    public static int? EntitySlot { get; } = ReadSlot();

    /// <summary>Scene played when an animal lieutenant is dismissed, from LEGACY_FAREWELLSCRIPT.</summary>
    public static int? FarewellSelector { get; } =
        int.TryParse(Environment.GetEnvironmentVariable("LEGACY_FAREWELLSCRIPT"), out var selector) &&
        selector > 0
            ? selector
            : null;

    /// <summary>Whether the byte in a farewell acknowledgement is read as a confirmation rather than as the roster slot.</summary>
    public static bool FarewellByteIsConfirmation { get; } =
        Environment.GetEnvironmentVariable("LEGACY_FAREWELLCONFIRM") == "1";

    private static int? ReadSlot()
    {
        var raw = Environment.GetEnvironmentVariable("LEGACY_SCRIPTARG");
        if (string.Equals(raw, "off", StringComparison.OrdinalIgnoreCase))
            return null;
        if (int.TryParse(raw, out var slot) && slot is >= 0 and <= MaximumSlot)
            return slot;
        return 0;
    }
}
