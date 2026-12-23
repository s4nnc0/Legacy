using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Game;

/// <summary>The nine client settings bytes of the 03:01 character record.</summary>
public static class ClientDisplaySettings
{
    public const int NameDisplayIndex = 3;
    public const byte NameOnly = 1;

    private const int CountOffset = 48;
    private const int TextEntries = 8;
    private const int MaximumTextLength = 0x97;
    private const int TrailingBlockLength = 10;
    private const int SettingsLength = 9;

    /// <summary>The folder of the kept settings.</summary>
    public const string FolderName = "display-settings";

    private static volatile DisplaySettingsTestingRule _rule = DisplaySettingsTestingRule.NameOnly;
    private static volatile string? _folder;
    private static long _reads;

    /// <summary>The rule of every 03:01 and task 27 afterwards (testing.displaySettings, set once at start in both roles).</summary>
    public static DisplaySettingsTestingRule Rule => _rule;

    /// <summary>The directory of the kept settings under saved.</summary>
    public static string? Folder => _folder;

    /// <summary>The kept files read since start (one a connection and character at most).</summary>
    internal static long Reads => Interlocked.Read(ref _reads);

    internal static Action<string>? WritingHook { get; set; }

    /// <summary>Sets the rule; a value outside the enum is refused and the rule stays.</summary>
    public static void Use(DisplaySettingsTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.displaySettings must be nameOnly or saved; the configuration gives {rule:D}.");
        _folder = FolderFor(Runtime.StatusFile.Installed?.Path, OperatingSystem.IsWindows() ? null : Environment.GetEnvironmentVariable("STATE_DIRECTORY"));
        _rule = rule;
    }

    /// <summary>
    /// <see cref="FolderName"/> beside the written status file, else in the state directory, else in <c>data</c> of the working directory.
    /// </summary>
    internal static string FolderFor(string? statusFilePath, string? stateDirectory) =>
        string.IsNullOrEmpty(statusFilePath) && string.IsNullOrEmpty(stateDirectory)
            ? Path.Combine(Environment.CurrentDirectory, "data", FolderName)
            : Path.Combine(Path.GetDirectoryName(Runtime.StatusFile.PathFor(statusFilePath, stateDirectory)) ?? ".", FolderName);

    /// <summary>The start line of testing.displaySettings.</summary>
    public static string StartLine(DisplaySettingsTestingRule rule) =>
        $"Display settings: {rule} (" + (rule == DisplaySettingsTestingRule.Saved
            ? "task 27 with the nine settings bytes is kept per character in " + FolderName + " and answered 0, " +
              "any other length is refused (-1); the character's next 03:01 carries them, its file read once a connection"
            : "03:01 carries Character Name Display 1, Name only; task 27 is refused (-1) and nothing is kept") + ").";

    /// <summary>What a connection holds of its character's kept settings: read once, replaced by its own task 27.</summary>
    private sealed record Kept(int Account, int Character, byte[]? Settings);

    private static class Connections
    {
        public static readonly ConditionalWeakTable<GameSessionContext, Kept> Table = new();
    }

    private static string FileOf(string folder, int account, int character) => Path.Combine(folder, $"{account}-{character}.bin");

    /// <summary>Saved: task 27 sends exactly the nine bytes read at character entry.</summary>
    public static GameProtocolResult Save(GameSessionContext session, int sequence,
        ReadOnlySpan<byte> payload)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (session.AccountId <= 0 || session.CharacterId <= 0 || payload.Length != SettingsLength || Folder is not { } folder)
            return GameProtocolResult.One(GameWireCodec.BuildResult(GameOpcode.SceneTaskAction, sequence, -1));
        var settings = payload.ToArray();
        var path = FileOf(folder, session.AccountId, session.CharacterId);
        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(temporary, settings);
            WritingHook?.Invoke(temporary);
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            ConsoleLog.Warning($"Game[{session.ConnectionId}] could not save display settings: {ex.Message}");
            return GameProtocolResult.One(GameWireCodec.BuildResult(GameOpcode.SceneTaskAction, sequence, -1));
        }
        Connections.Table.AddOrUpdate(session, new Kept(session.AccountId, session.CharacterId, settings));
        ConsoleLog.Info($"Game[{session.ConnectionId}] saved display settings: {Convert.ToHexString(settings)}.");
        return GameProtocolResult.One(GameWireCodec.BuildTaskOptionResult(sequence, 0, 27));
    }

    /// <summary>The character's kept settings, read once a connection and character; null when none of nine bytes is kept.</summary>
    private static byte[]? KeptFor(GameSessionContext session)
    {
        if (session.AccountId <= 0 || session.CharacterId <= 0 || Folder is not { } folder)
            return null;
        if (Connections.Table.TryGetValue(session, out var kept) && kept.Account == session.AccountId && kept.Character == session.CharacterId)
            return kept.Settings;
        Interlocked.Increment(ref _reads);
        byte[]? settings = null;
        try
        {
            var bytes = File.ReadAllBytes(FileOf(folder, session.AccountId, session.CharacterId));
            settings = bytes.Length == SettingsLength ? bytes : null;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ConsoleLog.Warning($"Game[{session.ConnectionId}] could not load display settings: {ex.Message}");
            return null;
        }
        Connections.Table.AddOrUpdate(session, new Kept(session.AccountId, session.CharacterId, settings));
        return settings;
    }

    public static GameProtocolResult Apply(GameSessionContext session, ReadOnlySpan<byte> request, GameProtocolResult response)
    {
        if (request.Length < 6 || (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(request) != GameOpcode.RoomState)
            return response;
        var sequence = request.Slice(2, 4);
        for (var f = 0; f < response.Frames.Count; f++)
        {
            var frame = response.Frames[f];
            for (var p = 0; p < frame.Packets.Count; p++)
            {
                var packet = frame.Packets[p];
                if (packet.Length < 6 || BinaryPrimitives.ReadUInt16BigEndian(packet) != (ushort)GameOpcode.RoomState ||
                    !packet.AsSpan(2, 4).SequenceEqual(sequence))
                    continue;
                var settings = SettingsOffset(packet);
                // testing.displaySettings saved: the character's kept nine bytes (KeptFor); nameOnly, or none kept: Name only.
                if (settings >= 0 && Rule == DisplaySettingsTestingRule.Saved && KeptFor(session) is { } kept) return Restore(session, response, f, p, settings, kept); else
                if (settings < 0 || packet[settings + NameDisplayIndex] == NameOnly)
                    return response;
                var patched = packet.ToArray();
                patched[settings + NameDisplayIndex] = NameOnly;
                ConsoleLog.Info($"Game[{session.ConnectionId}] character record: Character Name Display " +
                    $"{packet[settings + NameDisplayIndex]} -> {NameOnly} at wire offset {settings + NameDisplayIndex}.");
                var packets = frame.Packets.ToArray();
                packets[p] = patched;
                var frames = response.Frames.ToArray();
                frames[f] = frame with { Packets = packets };
                return new(frames);
            }
        }
        return response;
    }

    private static GameProtocolResult Restore(GameSessionContext session, GameProtocolResult response, int f, int p, int settings, byte[] kept)
    {
        var frame = response.Frames[f];
        var patched = frame.Packets[p].ToArray();
        kept.AsSpan().CopyTo(patched.AsSpan(settings, SettingsLength));
        ConsoleLog.Info($"Game[{session.ConnectionId}] restored display settings: {Convert.ToHexString(kept)} at wire offset {settings}.");
        var packets = frame.Packets.ToArray();
        packets[p] = patched;
        var frames = response.Frames.ToArray();
        frames[f] = frame with { Packets = packets };
        return new(frames);
    }

    public static int SettingsOffset(ReadOnlySpan<byte> packet)
    {
        const int payload = 2;
        var at = payload + CountOffset;
        if (packet.Length < payload + 8 || BinaryPrimitives.ReadInt32BigEndian(packet[(payload + 4)..]) < 0 ||
            packet.Length <= at)
            return -1;
        if (packet[at++] > 1)
            return -1;
        if (packet.Length <= at)
            return -1;
        at += 1 + packet[at] * 2;
        for (var table = 0; table < 2; table++)
        {
            for (var entry = 0; entry < TextEntries; entry++)
            {
                if (packet.Length < at + 3)
                    return -1;
                var length = BinaryPrimitives.ReadUInt16BigEndian(packet[(at + 1)..]);
                if (length > MaximumTextLength)
                    return -1;
                at += 3 + length;
            }
        }
        at += TrailingBlockLength;
        return packet.Length < at + SettingsLength ? -1 : at;
    }
}
