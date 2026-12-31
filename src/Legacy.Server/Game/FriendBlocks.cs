using System.Buffers.Binary;
using System.Text;
using Legacy.Server.Configuration;
using Legacy.Server.Persistence;
using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

/// <summary>
/// The block list of the Friends class (<see cref="Friends"/> answers its requests) and the question every other request asks of it.
/// </summary>
public static class FriendBlocks
{
    /// <summary>The C2S of the block list.</summary>
    public const ushort BlockRequest = 0x040F, UnblockRequest = 0x0410, ListRequest = 0x0411;

    /// <summary>The most bytes of a 040F or 0410.</summary>
    public const int MaximumRequest = 0x80;

    /// <summary>The highest origin a request may carry.</summary>
    public const int MaximumRequestOrigin = 0x81;

    /// <summary>The answers' negative results.</summary>
    public const int NoSuchCharacter = -304, AlreadyBlocked = -308, CannotBlock = -1112;

    public const int ListFull = unchecked((int)0xFFFF1150);

    /// <summary>The rows the 0411 parser and its handler hold.</summary>
    public const int ClientRows = 100;

    /// <summary>The characters whose blocks are held at once; past it the map starts again empty.</summary>
    public const int RememberedCharacters = 4096;

    private static volatile FriendBlocksTestingRule _rule = FriendBlocksTestingRule.Off;

    /// <summary>The rule of the block list afterwards (testing.friendBlocks, set once at start in both roles).</summary>
    public static FriendBlocksTestingRule Rule => _rule;

    /// <summary>The block list's own switch.</summary>
    public static bool On => _rule != FriendBlocksTestingRule.Off;

    /// <summary>Sets the rule; a value outside the enum is refused and the rule stays.</summary>
    public static void Use(FriendBlocksTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.friendBlocks must be off or retail; the configuration gives {rule:D}.");
        _rule = rule;
    }

    /// <summary>The start line of testing.friendBlocks.</summary>
    public static string StartLine() => _rule == FriendBlocksTestingRule.Off
        ? "Friend blocks: Off (no row 57 Block on another player; under friends retail 040F and 0410 get -1112 #243 and 0411 an empty list; no stored block filters anything)."
        : "Friend blocks: Retail (row 57 Block, 040F / 0410 / 0411 and the block filters, under testing.friends retail).";

    private sealed record Entry(HashSet<int> Blocks, HashSet<int> Blockers)
    {
        public bool Holds(int other) => Blocks.Contains(other) || Blockers.Contains(other);
    }

    private static readonly object Gate = new();
    private static readonly Dictionary<int, Entry> Entries = [];
    private static WeakReference<IGameRepository>? _storage;
    private static long _generation;

    internal static Action? EnteredProbe { get; set; }

    internal static object Lock => Gate;

    public static bool IsBlockedEither(IGameRepository repository, FriendKey a, FriendKey b)
    {
        ArgumentNullException.ThrowIfNull(repository);
        if (a.CharacterId <= 0 || b.CharacterId <= 0 || a.CharacterId == b.CharacterId)
            return false;
        long generation;
        lock (Gate)
        {
            EnteredProbe?.Invoke();
            if (_storage is null || !_storage.TryGetTarget(out var held) || !ReferenceEquals(held, repository))
            {
                Entries.Clear();
                _storage = new WeakReference<IGameRepository>(repository);
                _generation++;
            }
            if (Entries.TryGetValue(a.CharacterId, out var known))
                return known.Holds(b.CharacterId);
            if (Entries.TryGetValue(b.CharacterId, out known))
                return known.Holds(a.CharacterId);
            generation = _generation;
        }
        if (!FriendStore.Supports(repository))
            return false;
        var entry = new Entry([.. FriendStore.BlocksOf(repository, a).Select(row => row.CharacterId)], [.. FriendStore.BlockersOf(repository, a)]);
        lock (Gate)
        {
            EnteredProbe?.Invoke();
            if (_generation == generation)
            {
                if (Entries.Count >= RememberedCharacters)
                    Entries.Clear();
                Entries[a.CharacterId] = entry;
            }
        }
        return entry.Holds(b.CharacterId);
    }

    /// <summary>A block between the two characters was made or removed: neither is held any longer.</summary>
    public static void Invalidate(int a, int b)
    {
        lock (Gate)
        {
            EnteredProbe?.Invoke();
            Entries.Remove(a);
            Entries.Remove(b);
            _generation++;
        }
    }

    /// <summary>The character is no longer held (its last connection ended).</summary>
    public static void Forget(int characterId)
    {
        lock (Gate)
        {
            EnteredProbe?.Invoke();
            Entries.Remove(characterId);
        }
    }

    /// <summary>Whether the character is held.</summary>
    internal static bool Holds(int characterId)
    {
        lock (Gate) return Entries.ContainsKey(characterId);
    }

    /// <summary>Hook: forgets every character.</summary>
    internal static void Reset()
    {
        lock (Gate)
        {
            Entries.Clear();
            _storage = null;
            _generation++;
        }
    }

    /// <summary>
    /// A 040F / 0410 [seq][name][00][u16 origin] after the sequence (and the id of 0410): the name before its NUL, which ends the packet
    /// but for the origin.
    /// </summary>
    public static bool TryNamed(ReadOnlySpan<byte> rest, out string name, out ushort origin)
    {
        name = "";
        origin = 0;
        var end = rest.IndexOf((byte)0);
        if (end <= 0 || end + 3 != rest.Length)
            return false;
        origin = BinaryPrimitives.ReadUInt16BigEndian(rest[(end + 1)..]);
        if (origin > MaximumRequestOrigin)
            return false;
        try
        {
            name = Strict.GetString(rest[..end]);
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
        return name.Length > 0 && !name.Any(char.IsControl);
    }

    private static readonly UTF8Encoding Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>The name of a 040F / 0410 answer: up to its first NUL and cut at 30 bytes, never inside a character.</summary>
    public static byte[] AnswerName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var end = name.IndexOf('\0');
        if (end >= 0)
            name = name[..end];
        name = Login.CharacterNames.Wire(name);
        var at = 0;
        var bytes = 0;
        while (at < name.Length)
        {
            var width = char.IsHighSurrogate(name[at]) && at + 1 < name.Length && char.IsLowSurrogate(name[at + 1]) ? 2 : 1;
            var size = Encoding.UTF8.GetByteCount(name.AsSpan(at, width));
            if (bytes + size > TownChat.NameBytes)
                break;
            bytes += size;
            at += width;
        }
        return Encoding.UTF8.GetBytes(name[..at]);
    }

    /// <summary>The origin of an answer: the stored one when the creation screen offers it, otherwise 0.</summary>
    public static ushort AnswerOrigin(short origin) =>
        (int)origin is >= TownChat.FirstOrigin and <= TownChat.LastOrigin ? (ushort)origin : (ushort)0;

    /// <summary>040F / 0410 [seq][result], 8 bytes: a refusal (or the answer of before, 0xFFFF1514 / 0).</summary>
    public static byte[] BuildRefused(ushort opcode, int sequence, int result)
    {
        if (opcode is not (BlockRequest or UnblockRequest))
            throw new ArgumentOutOfRangeException(nameof(opcode));
        var writer = Begin(opcode, sequence);
        writer.WriteInt32(result);
        return writer.ToArray();
    }

    /// <summary>040F / 0410 [seq][0][u32 id][name][00][u16 origin]: the block made or removed.</summary>
    public static byte[] BuildDone(ushort opcode, int sequence, int id, ReadOnlySpan<byte> name, ushort origin)
    {
        if (opcode is not (BlockRequest or UnblockRequest))
            throw new ArgumentOutOfRangeException(nameof(opcode));
        if (id < SocialId.Base)
            throw new ArgumentOutOfRangeException(nameof(id), "an answer names a character id");
        if (name.Length > TownChat.NameBytes || name.IndexOf((byte)0) >= 0)
            throw new ArgumentOutOfRangeException(nameof(name), "a name is 30 bytes at most, without a NUL");
        if (origin > TownChat.LastOrigin)
            throw new ArgumentOutOfRangeException(nameof(origin), "an origin is 0 or one the creation screen offers");
        var writer = Begin(opcode, sequence);
        writer.WriteInt32(0);
        writer.WriteInt32(id);
        writer.WriteBytes(name);
        writer.WriteByte(0);
        writer.WriteUInt16(origin);
        return writer.ToArray();
    }

    /// <summary>
    /// 0411 [seq][0][N] N rows [u32 id][name][00][u16 origin]: at most <see cref="ClientRows"/>, each name of ten characters at most.
    /// </summary>
    internal static byte[] BuildList(int sequence, IReadOnlyList<FriendsWire.Row> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count > ClientRows)
            throw new ArgumentOutOfRangeException(nameof(rows), "a block list carries at most 100 rows");
        var writer = Begin(ListRequest, sequence);
        writer.WriteInt32(0);
        writer.WriteUInt16((ushort)rows.Count);
        foreach (var row in rows)
        {
            if (row.Id < SocialId.Base || row.Name.Length > TownChat.NameBytes || row.Name.AsSpan().IndexOf((byte)0) >= 0 ||
                Encoding.UTF8.GetCharCount(row.Name) > FriendsWire.ListNameCharacters || row.Origin > TownChat.LastOrigin)
                throw new ArgumentOutOfRangeException(nameof(rows), "a row names a character id, a name of ten characters at most and an origin of 59 at most");
            writer.WriteInt32(row.Id);
            writer.WriteBytes(row.Name);
            writer.WriteByte(0);
            writer.WriteUInt16(row.Origin);
        }
        return writer.ToArray();
    }

    private static NetworkPacketWriter Begin(ushort opcode, int sequence)
    {
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(opcode);
        writer.WriteInt32(sequence);
        return writer;
    }
}
