using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using Legacy.Server.Protocol;

namespace Legacy.Server.Security;

public sealed class LegacyKeyAgreement
{
    private static readonly BigInteger Prime = BigInteger.Parse(
        "0FFFFFFFFFFFFFFFFC90FDAA22168C234C4C6628B80DC1CD129024E088A67CC74020BBEA63B139B22514A08798E3404DDEF9519B3CD3A431B302B0A6DF25F14374FE1356D6D51C245E485B576625E7EC6F44C42E9A63A3620FFFFFFFFFFFFFFFF",
        NumberStyles.HexNumber);
    private static readonly BigInteger Generator = new(2);

    private readonly int _keyLength;
    private readonly BigInteger _privateValue;
    private readonly BigInteger _publicValue;

    public LegacyKeyAgreement(int keyLength = 16)
    {
        if (keyLength is not (16 or 24 or 32))
            throw new ArgumentOutOfRangeException(nameof(keyLength));
        _keyLength = keyLength;
        _privateValue = CreatePrivateValue();
        _publicValue = BigInteger.ModPow(Generator, _privateValue, Prime);
    }

    public byte[] CreateServerHello()
    {
        var publicBytes = _publicValue.ToByteArray(isUnsigned: true, isBigEndian: true);
        var primeBytes = Prime.ToByteArray(isUnsigned: true, isBigEndian: true);
        var generatorBytes = Generator.ToByteArray(isUnsigned: true, isBigEndian: true);
        if (publicBytes.Length > 256 || primeBytes.Length > 256 || generatorBytes.Length > 256)
            throw new InvalidOperationException("Key-agreement field exceeds the one-byte length encoding.");

        var writer = new NetworkPacketWriter();
        writer.WriteByte(checked((byte)(publicBytes.Length - 1)));
        writer.WriteBytes(publicBytes);
        writer.WriteByte(checked((byte)(primeBytes.Length - 1)));
        writer.WriteByte(checked((byte)(generatorBytes.Length - 1)));
        writer.WriteBytes(primeBytes);
        writer.WriteBytes(generatorBytes);
        return writer.ToArray();
    }

    public byte[] AcceptClientHello(ReadOnlySpan<byte> payload)
    {
        var reader = new NetworkPacketReader(payload);
        if (!reader.TryReadByte(out var encodedLength) ||
            !reader.TryReadBytes(encodedLength + 1, out var publicBytes) ||
            reader.Remaining != 0)
        {
            throw new InvalidDataException("Client key exchange is malformed.");
        }

        var clientPublic = new BigInteger(publicBytes, isUnsigned: true, isBigEndian: true);
        if (clientPublic <= 1 || clientPublic >= Prime - 1)
            throw new InvalidDataException("Client public key is outside the accepted group range.");
        var secret = BigInteger.ModPow(clientPublic, _privateValue, Prime)
            .ToByteArray(isUnsigned: true, isBigEndian: true);
        if (secret.Length < _keyLength)
            throw new CryptographicException("Negotiated secret is shorter than the AES key.");
        return secret.AsSpan(0, _keyLength).ToArray();
    }

    private static BigInteger CreatePrivateValue()
    {
        var bytes = new byte[Prime.GetByteCount(isUnsigned: true)];
        BigInteger candidate;
        do
        {
            RandomNumberGenerator.Fill(bytes);
            candidate = new BigInteger(bytes, isUnsigned: true, isBigEndian: true) % (Prime - 3) + 2;
        } while (candidate <= 1 || candidate >= Prime - 1);
        CryptographicOperations.ZeroMemory(bytes);
        return candidate;
    }
}
