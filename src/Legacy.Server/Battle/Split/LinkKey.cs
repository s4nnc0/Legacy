using System.Security.Cryptography;
using System.Text;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle.Split;

/// <summary>The shared key of the link: 32 bytes written as 64 hex characters (openssl rand -hex 32).</summary>
public static class LinkKey
{
    public const int Length = 32;

    /// <summary>The key file when keyPath is empty on Linux.</summary>
    public const string LinuxDefault = "/etc/legacy/battle-link.key";

    /// <summary>The key file when keyPath is empty on this machine.</summary>
    public static string DefaultPath => DefaultPathHook ?? (OperatingSystem.IsWindows()
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Legacy", "battle-link.key")
        : LinuxDefault);

    internal static string? DefaultPathHook { get; set; }

    public static byte[] Load(string keyPath, ServerRole role)
    {
        var named = !string.IsNullOrWhiteSpace(keyPath);
        var path = named ? keyPath : DefaultPath;
        if (!File.Exists(path))
        {
            if (named || !(OperatingSystem.IsWindows() || DefaultPathHook is not null))
                throw new InvalidDataException(
                    $"testing.battleProcessLink.keyPath: the link key {path} does not exist ({role} role); write it with " +
                    "'openssl rand -hex 32' (mode 0640, owner root, group legacy).");
            Create(path);
        }
        var key = Parse(ReadShared(path), path);
        if (!OperatingSystem.IsWindows())
            WarnIfOpen(path);
        return key;
    }

    /// <summary>The key file's text, opened with read, write and delete sharing.</summary>
    private static string ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, Encoding.ASCII);
        return reader.ReadToEnd();
    }

    /// <summary>64 hex characters (whitespace around them is ignored) as 32 bytes.</summary>
    internal static byte[] Parse(string text, string path)
    {
        var hex = text.Trim();
        if (hex.Length != Length * 2 || !hex.All(Uri.IsHexDigit))
            throw new InvalidDataException(
                $"testing.battleProcessLink.keyPath: {path} does not hold 64 hex characters (32 bytes).");
        return Convert.FromHexString(hex);
    }

    /// <summary>
    /// Makes the default key once: written to a file of its own, then moved into place without overwriting, so two processes that start
    /// together end with the same key.
    /// </summary>
    private static void Create(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = $"{path}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temporary, Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(Length)), Encoding.ASCII);
            try
            {
                File.Move(temporary, path, overwrite: false);
                ConsoleLog.Info($"Battle link key made at {path}.");
            }
            catch (IOException) when (File.Exists(path))
            {
            }
        }
        finally
        {
            try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    private static void WarnIfOpen(string path)
    {
        try
        {
            if ((File.GetUnixFileMode(path) & (UnixFileMode.OtherRead | UnixFileMode.OtherWrite)) != 0)
                ConsoleLog.Warning($"Battle link key {path} is readable by every user; mode 0640 (root:legacy) keeps it to the server.");
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
