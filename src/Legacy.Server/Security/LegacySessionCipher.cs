using System.Security.Cryptography;

namespace Legacy.Server.Security;

public sealed class LegacySessionCipher : IDisposable
{
    private const int BlockLength = 16;
    private readonly Aes _aes;
    private readonly ICryptoTransform _encryptor;
    private readonly ICryptoTransform _decryptor;
    private readonly byte[] _sendFeedback = new byte[BlockLength];
    private readonly byte[] _receiveFeedback = new byte[BlockLength];

    public LegacySessionCipher(ReadOnlySpan<byte> key)
    {
        if (key.Length is not (16 or 24 or 32))
            throw new ArgumentException("AES key length must be 16, 24, or 32 bytes.", nameof(key));
        _aes = Aes.Create();
        _aes.Mode = CipherMode.ECB;
        _aes.Padding = PaddingMode.None;
        _aes.Key = key.ToArray();
        _encryptor = _aes.CreateEncryptor();
        _decryptor = _aes.CreateDecryptor();
    }

    public byte[] Encrypt(ReadOnlySpan<byte> plaintext)
    {
        if (plaintext.IsEmpty)
            throw new ArgumentException("The legacy transport does not send empty encrypted messages.", nameof(plaintext));

        var paddedLength = checked(((plaintext.Length - 1) / BlockLength + 1) * BlockLength);
        var output = new byte[paddedLength + 1];
        var block = new byte[BlockLength];
        var encrypted = new byte[BlockLength];

        for (var offset = 0; offset < paddedLength; offset += BlockLength)
        {
            var remaining = Math.Min(BlockLength, plaintext.Length - offset);
            Array.Clear(block);
            plaintext.Slice(offset, remaining).CopyTo(block);
            if (remaining < BlockLength)
            {
                for (var index = remaining; index < BlockLength; index++)
                    block[index] = _sendFeedback[index - remaining];
            }
            for (var index = 0; index < BlockLength; index++)
                block[index] ^= _sendFeedback[index];

            _encryptor.TransformBlock(block, 0, BlockLength, encrypted, 0);
            encrypted.CopyTo(output, offset);
            encrypted.CopyTo(_sendFeedback, 0);
        }

        output[^1] = checked((byte)(paddedLength - plaintext.Length));
        return output;
    }

    public byte[] Decrypt(ReadOnlySpan<byte> ciphertext)
    {
        if (ciphertext.Length < BlockLength + 1 || (ciphertext.Length - 1) % BlockLength != 0)
            throw new InvalidDataException("Encrypted message length is invalid.");
        var padding = ciphertext[^1] % BlockLength;
        var plaintextLength = ciphertext.Length - 1 - padding;
        if (plaintextLength <= 0)
            throw new InvalidDataException("Encrypted message has no plaintext.");

        var output = new byte[plaintextLength];
        var decrypted = new byte[BlockLength];
        var cipherBlock = new byte[BlockLength];
        var remaining = plaintextLength;
        var offset = 0;

        while (remaining > 0)
        {
            ciphertext.Slice(offset, BlockLength).CopyTo(cipherBlock);
            _decryptor.TransformBlock(cipherBlock, 0, BlockLength, decrypted, 0);
            for (var index = 0; index < BlockLength; index++)
                decrypted[index] ^= _receiveFeedback[index];
            var copyLength = Math.Min(BlockLength, remaining);
            decrypted.AsSpan(0, copyLength).CopyTo(output.AsSpan(offset));
            cipherBlock.CopyTo(_receiveFeedback, 0);
            offset += BlockLength;
            remaining -= copyLength;
        }

        return output;
    }

    public void Dispose()
    {
        _encryptor.Dispose();
        _decryptor.Dispose();
        _aes.Dispose();
        CryptographicOperations.ZeroMemory(_sendFeedback);
        CryptographicOperations.ZeroMemory(_receiveFeedback);
    }
}
