using Legacy.Server.Security;

namespace Legacy.Server.Transport;

/// <summary>Legacy Battle replies contain one raw opcode packet per encrypted outer frame.</summary>
public static class BattleTransportFrames
{
    public const int MaximumEncryptedFrameLength = 60 * 1024;
    // Reserve a full AES block so padding plus its count byte fit the frame.
    public const int MaximumResponseLength = MaximumEncryptedFrameLength - 16;

    public static byte[] EncodeResponse(
        LegacySessionCipher cipher,
        ReadOnlySpan<byte> packet)
    {
        ArgumentNullException.ThrowIfNull(cipher);
        // Validate before Encrypt advances this connection's send feedback.
        if (packet.Length is < 2 or > MaximumResponseLength)
            throw new ArgumentOutOfRangeException(nameof(packet));

        return LengthPrefixedFrames.Encode(cipher.Encrypt(packet));
    }
}
