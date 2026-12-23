using System.Buffers.Binary;
using System.Text;

namespace Legacy.Server.Protocol;

public ref struct NetworkPacketReader
{
    private readonly ReadOnlySpan<byte> _payload;
    private int _offset;

    public NetworkPacketReader(ReadOnlySpan<byte> payload) => _payload = payload;

    public readonly int Consumed => _offset;
    public readonly int Remaining => _payload.Length - _offset;
    public readonly ReadOnlySpan<byte> Unread => _payload[_offset..];

    public bool TryReadByte(out byte value)
    {
        if (Remaining < 1)
        {
            value = 0;
            return false;
        }
        value = _payload[_offset++];
        return true;
    }

    public bool TryReadUInt16(out ushort value)
    {
        if (Remaining < sizeof(ushort))
        {
            value = 0;
            return false;
        }
        value = BinaryPrimitives.ReadUInt16BigEndian(_payload[_offset..]);
        _offset += sizeof(ushort);
        return true;
    }

    public bool TryReadInt16(out short value)
    {
        if (!TryReadUInt16(out var unsigned))
        {
            value = 0;
            return false;
        }
        value = unchecked((short)unsigned);
        return true;
    }

    public bool TryReadUInt32(out uint value)
    {
        if (Remaining < sizeof(uint))
        {
            value = 0;
            return false;
        }
        value = BinaryPrimitives.ReadUInt32BigEndian(_payload[_offset..]);
        _offset += sizeof(uint);
        return true;
    }

    public bool TryReadInt32(out int value)
    {
        if (!TryReadUInt32(out var unsigned))
        {
            value = 0;
            return false;
        }
        value = unchecked((int)unsigned);
        return true;
    }

    public bool TryReadBytes(int count, out ReadOnlySpan<byte> value)
    {
        if (count < 0 || Remaining < count)
        {
            value = default;
            return false;
        }
        value = _payload.Slice(_offset, count);
        _offset += count;
        return true;
    }

    public bool TryReadNullTerminatedUtf8(int maximumBytes, out string value)
    {
        var bounded = Unread[..Math.Min(Remaining, maximumBytes)];
        var terminator = bounded.IndexOf((byte)0);
        if (terminator < 0)
        {
            value = string.Empty;
            return false;
        }
        value = Encoding.UTF8.GetString(bounded[..terminator]);
        _offset += terminator + 1;
        return true;
    }

    public bool TryReadFixedUtf8(int byteCount, out string value)
    {
        if (!TryReadBytes(byteCount, out var bytes))
        {
            value = string.Empty;
            return false;
        }
        var terminator = bytes.IndexOf((byte)0);
        value = Encoding.UTF8.GetString(terminator >= 0 ? bytes[..terminator] : bytes);
        return true;
    }
}
