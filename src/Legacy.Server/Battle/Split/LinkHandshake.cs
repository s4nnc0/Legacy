using System.Security.Cryptography;
using System.Text;

namespace Legacy.Server.Battle.Split;

/// <summary>The mutual proof of the key and the decision of the mode.</summary>
internal static class LinkHandshake
{
    public const int NonceLength = 32;
    public const int MacLength = 32;
    public const string TooManyParts = "(parts)";

    public static byte[] Nonce() => RandomNumberGenerator.GetBytes(NonceLength);

    public static byte[] Mac(ReadOnlySpan<byte> key, char side, ReadOnlySpan<byte> nonce)
    {
        Span<byte> data = stackalloc byte[1 + NonceLength];
        if (nonce.Length != NonceLength)
            throw new ArgumentOutOfRangeException(nameof(nonce));
        data[0] = (byte)side;
        nonce.CopyTo(data[1..]);
        return HMACSHA256.HashData(key, data);
    }

    public static bool Verify(ReadOnlySpan<byte> key, char side, ReadOnlySpan<byte> nonce, byte[]? mac) =>
        mac is { Length: MacLength } && nonce.Length == NonceLength &&
        CryptographicOperations.FixedTimeEquals(Mac(key, side, nonce), mac);

    /// <summary>Every part as the first 8 hex characters of the SHA-256 of its value.</summary>
    public static Dictionary<string, string> Compact(IReadOnlyDictionary<string, string>? parts)
    {
        var compact = new Dictionary<string, string>(StringComparer.Ordinal);
        if (parts is null)
            return compact;
        foreach (var (name, value) in parts)
            compact[name] = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value ?? "")))[..8];
        return compact;
    }

    /// <summary>The names of the parts that differ or that one side lacks, sorted.</summary>
    public static List<string> Differing(IReadOnlyDictionary<string, string>? mine, IReadOnlyDictionary<string, string>? theirs)
    {
        mine ??= new Dictionary<string, string>();
        theirs ??= new Dictionary<string, string>();
        if (mine.ContainsKey(TooManyParts) || theirs.ContainsKey(TooManyParts))
            return [TooManyParts];
        return mine.Keys.Union(theirs.Keys, StringComparer.Ordinal)
            .Where(name => !mine.TryGetValue(name, out var left) || !theirs.TryGetValue(name, out var right) ||
                           !string.Equals(left, right, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>Place when the contract (major, minor, message schema) and the rules are the same.</summary>
    public static (LinkMode Mode, string? Reason) Decide(int major, int minor, string schema, string fingerprint,
        IReadOnlyDictionary<string, string>? parts, int theirMajor, int theirMinor, string? theirSchema,
        string? theirFingerprint, IReadOnlyDictionary<string, string>? theirParts)
    {
        if (major != theirMajor)
            return (LinkMode.Refuse, $"contract {major}.{minor} against {theirMajor}.{theirMinor}");
        if (!string.Equals(schema, theirSchema, StringComparison.Ordinal))
            return (LinkMode.Refuse, $"message schema {Short(schema)} against {Short(theirSchema)}");
        if (minor != theirMinor)
            return (LinkMode.SettleOnly, $"contract {major}.{minor} against {theirMajor}.{theirMinor}");
        if (!string.Equals(fingerprint, theirFingerprint, StringComparison.Ordinal))
        {
            var names = Differing(parts, theirParts);
            return (LinkMode.SettleOnly, "rules differ: " + (names.Count == 0 ? "(no part named)" : string.Join(", ", names)));
        }
        return (LinkMode.Place, null);
    }

    /// <summary>The stricter of two modes.</summary>
    public static LinkMode Stricter(LinkMode left, LinkMode right) => (LinkMode)Math.Max((int)left, (int)right);

    public static string Short(string? hash) => string.IsNullOrEmpty(hash) ? "(none)" : hash.Length <= 12 ? hash : hash[..12];
}

/// <summary>The outbox keys of the messages the link layer itself confirms.</summary>
internal static class LinkKeys
{
    public static string Retire(Guid gameEpoch, long sourceConnectionId, long generation) =>
        $"{gameEpoch:N}/{sourceConnectionId}/{generation}";
}
