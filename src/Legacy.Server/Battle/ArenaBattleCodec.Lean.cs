using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace Legacy.Server.Battle;

public static partial class ArenaBattleCodec
{
    public sealed partial class Events
    {
        /// <summary>Head fields a lean list keeps apart (S2C 68 takes 4); more go into the list itself.</summary>
        public const int HeadCapacity = 8;

        /// <summary>The field list of a lean list, with its head slot (only lean lists carry one).</summary>
        private sealed class LeanFields : List<(uint Value, int Bits)>
        {
            public readonly (uint Value, int Bits)[] Head = new (uint Value, int Bits)[HeadCapacity];
            public int HeadCount;
        }

        private readonly bool _lean;

        public Events()
        {
        }

        /// <summary>A lean relay list (<see cref="Configuration.BattleLocksTestingRule.Lean"/>).</summary>
        internal Events(bool lean)
        {
            _lean = lean;
            if (lean)
                _fields = new LeanFields();
        }

        internal bool IsLean => _lean;

        private LeanFields Lean => (LeanFields)_fields;

        /// <summary>The list empty again, its capacity kept (a lean relay list before its next report).</summary>
        internal void Reset()
        {
            _fields.Clear();
            if (_lean)
                Lean.HeadCount = 0;
            Count = 0;
        }

        /// <summary>One field with <see cref="Add"/>'s check; Count is left to the caller.</summary>
        private Events Put(uint value, int bits)
        {
            if (bits is <= 0 or > 32 || bits < 32 && value >= 1u << bits)
                throw new ArgumentOutOfRangeException(nameof(value));
            _fields.Add((value, bits));
            return this;
        }

        /// <summary>S2C 68 at the head, as Prepend(ClockFields(participant, frame, time)) puts it, without an array.</summary>
        internal Events PrependClock(int participant, uint frame, uint time)
        {
            if (participant is < 0 or > 24 || frame >= 1u << 17 || time >= 1u << 17)
                throw new ArgumentOutOfRangeException(nameof(participant));
            if (!_lean || Lean.HeadCount + 4 > HeadCapacity)
                return Prepend(ClockFields(participant, frame, time));
            var lean = Lean;
            ShiftHead(lean, 4);
            lean.Head[0] = (68, 7);
            lean.Head[1] = ((uint)participant, 5);
            lean.Head[2] = (frame, 17);
            lean.Head[3] = (time, 17);
            lean.HeadCount += 4;
            Count++;
            return this;
        }

        private Events PrependLean((uint Value, int Bits)[] fields)
        {
            foreach (var (value, bits) in fields)
                if (bits is <= 0 or > 32 || bits < 32 && value >= 1u << bits)
                    throw new ArgumentOutOfRangeException(nameof(fields));
            var lean = Lean;
            if (lean.HeadCount + fields.Length > HeadCapacity)
            {
                // The head does not hold them: it goes into the list first, then the new fields before it.
                _fields.InsertRange(0, lean.Head.AsSpan(0, lean.HeadCount));
                lean.HeadCount = 0;
                _fields.InsertRange(0, fields);
                Count++;
                return this;
            }
            ShiftHead(lean, fields.Length);
            fields.CopyTo(lean.Head, 0);
            lean.HeadCount += fields.Length;
            Count++;
            return this;
        }

        private static void ShiftHead(LeanFields lean, int by)
        {
            for (var index = lean.HeadCount - 1; index >= 0; index--)
                lean.Head[index + by] = lean.Head[index];
        }

        private byte[] BuildLean(int sequence)
        {
            var fields = CollectionsMarshal.AsSpan(_fields);
            var head = Lean.Head.AsSpan(0, Lean.HeadCount);
            var bits = 7;
            foreach (var field in head)
                bits += field.Bits;
            foreach (var field in fields)
                bits += field.Bits;
            var packet = new byte[7 + (bits + 7) / 8];
            packet[0] = 0x65;
            BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(1), sequence);
            var payload = packet.AsSpan(7);
            var cursor = 0;
            foreach (var (value, count) in head)
                WriteField(payload, ref cursor, value, count);
            foreach (var (value, count) in fields)
                WriteField(payload, ref cursor, value, count);
            return packet;
        }

        /// <summary>The low <paramref name="count"/> bits of the value at the cursor, LSB first, up to 8 bits per byte touched.</summary>
        private static void WriteField(Span<byte> payload, ref int cursor, uint value, int count)
        {
            while (count > 0)
            {
                var shift = cursor & 7;
                var take = Math.Min(8 - shift, count);
                payload[cursor >> 3] |= (byte)((value & ((1u << take) - 1)) << shift);
                value >>= take;
                cursor += take;
                count -= take;
            }
        }

        /// <summary><see cref="Relay"/> on a lean list: the same fields, one at a time.</summary>
        internal Events RelayLean(byte clientEvent, byte role, ReadOnlySpan<byte> payload, int bodyOffset)
        {
            const int common = 113;
            switch (clientEvent)
            {
                case 11:
                    return AddRawChunked(35, role, payload, bodyOffset + 7, common - 7);
                case 12:
                    return AddRawChunked(51, role, payload, bodyOffset + 7, common - 7);
                case 10:
                {
                    AddRawChunked(34, role, payload, bodyOffset + 7, common - 7);
                    var extras = bodyOffset + common;
                    var flag = ReadBits(payload, extras, 1);
                    Put(ReadBits(payload, extras + 1, 9), 9).Put(ReadBits(payload, extras + 10, 9), 9)
                        .Put(ReadBits(payload, extras + 19, 12), 12).Put(ReadBits(payload, extras + 31, 7), 7)
                        .Put(ReadBits(payload, extras + 38, 8), 8).Put(flag, 1).Put(0, 2);
                    // Relay adds these as one more Add (a new event in Count).
                    Count++;
                    return this;
                }
                default:
                    throw new ArgumentOutOfRangeException(nameof(clientEvent));
            }
        }

        /// <summary>A raw body and a trailing field (S2C 55 and S2C 10: 2 bits), as AddRaw then Append((value, bits)).</summary>
        internal Events RawThenLean(uint id, byte role, ReadOnlySpan<byte> source, int bitOffset, int bitCount, uint value, int bits)
        {
            AddRawChunked(id, role, source, bitOffset, bitCount);
            return Put(value, bits);
        }
    }
}
