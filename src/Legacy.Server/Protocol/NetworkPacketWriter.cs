using System.Buffers;
using System.Buffers.Binary;
using System.Text;

namespace Legacy.Server.Protocol;

public sealed class NetworkPacketWriter
{
    private readonly ArrayBufferWriter<byte> _buffer = new();

    public int Length => _buffer.WrittenCount;
    public ReadOnlySpan<byte> WrittenSpan => _buffer.WrittenSpan;

    public void WriteByte(byte value)
    {
        _buffer.GetSpan(1)[0] = value;
        _buffer.Advance(1);
    }

    public void WriteUInt16(ushort value)
    {
        BinaryPrimitives.WriteUInt16BigEndian(_buffer.GetSpan(sizeof(ushort)), value);
        _buffer.Advance(sizeof(ushort));
    }

    public void WriteInt16(short value) => WriteUInt16(unchecked((ushort)value));

    public void WriteUInt32(uint value)
    {
        BinaryPrimitives.WriteUInt32BigEndian(_buffer.GetSpan(sizeof(uint)), value);
        _buffer.Advance(sizeof(uint));
    }

    public void WriteInt32(int value) => WriteUInt32(unchecked((uint)value));

    public void WriteBytes(ReadOnlySpan<byte> value)
    {
        value.CopyTo(_buffer.GetSpan(value.Length));
        _buffer.Advance(value.Length);
    }

    public void WriteNullTerminatedUtf8(string value)
    {
        var byteCount = Encoding.UTF8.GetByteCount(value);
        var target = _buffer.GetSpan(byteCount + 1);
        Encoding.UTF8.GetBytes(value, target);
        target[byteCount] = 0;
        _buffer.Advance(byteCount + 1);
    }

    public void WriteFixedUtf8(string value, int byteCount)
    {
        if (byteCount <= 0)
            throw new ArgumentOutOfRangeException(nameof(byteCount));
        var target = _buffer.GetSpan(byteCount)[..byteCount];
        target.Clear();
        var maximumPayload = byteCount - 1;
        if (Encoding.UTF8.GetByteCount(value) > maximumPayload)
            throw new ArgumentException($"UTF-8 value exceeds {maximumPayload} bytes.", nameof(value));
        Encoding.UTF8.GetBytes(value, target);
        _buffer.Advance(byteCount);
    }

    public byte[] ToArray() => _buffer.WrittenSpan.ToArray();
}
