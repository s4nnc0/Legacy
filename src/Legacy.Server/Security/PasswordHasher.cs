using System.Security.Cryptography;
using Legacy.Server.Domain;

namespace Legacy.Server.Security;

public static class PasswordHasher
{
    public const string AlgorithmName = "PBKDF2-SHA256";
    public const int DefaultIterations = 210_000;
    private const int SaltLength = 16;
    private const int HashLength = 32;

    public static PasswordCredential Create(string password, int iterations = DefaultIterations)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(password);
        if (iterations < 100_000)
            throw new ArgumentOutOfRangeException(nameof(iterations));
        var salt = RandomNumberGenerator.GetBytes(SaltLength);
        var hash = Rfc2898DeriveBytes.Pbkdf2(
            password,
            salt,
            iterations,
            HashAlgorithmName.SHA256,
            HashLength);
        return new PasswordCredential(
            AlgorithmName,
            iterations,
            Convert.ToBase64String(salt),
            Convert.ToBase64String(hash));
    }

    public static bool Verify(string password, PasswordCredential credential)
    {
        ArgumentNullException.ThrowIfNull(password);
        ArgumentNullException.ThrowIfNull(credential);
        if (!string.Equals(credential.Algorithm, AlgorithmName, StringComparison.Ordinal) ||
            credential.Iterations < 100_000)
        {
            return false;
        }

        try
        {
            var salt = Convert.FromBase64String(credential.Salt);
            var expected = Convert.FromBase64String(credential.Hash);
            if (salt.Length != SaltLength || expected.Length != HashLength)
                return false;
            var actual = Rfc2898DeriveBytes.Pbkdf2(
                password,
                salt,
                credential.Iterations,
                HashAlgorithmName.SHA256,
                expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
