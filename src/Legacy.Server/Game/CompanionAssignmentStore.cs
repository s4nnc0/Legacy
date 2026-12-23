using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Game;

/// <summary>Local test-period companion selection; physical riding remains session-only.</summary>
internal static class CompanionAssignmentStore
{
    private static readonly object Gate = new();
    private static volatile CompanionAssignmentsTestingRule _rule = CompanionAssignmentsTestingRule.Transient;
    public static CompanionAssignmentsTestingRule Rule => _rule;
    internal static string? FolderHook { get; set; }

    public static void Use(CompanionAssignmentsTestingRule rule)
    {
        if (!Enum.IsDefined(rule)) throw new ArgumentOutOfRangeException(nameof(rule));
        _rule = rule;
    }

    private static bool Enabled(GameSessionContext session) =>
        Rule == CompanionAssignmentsTestingRule.Saved && !ProgressionRules.Retail &&
        session.AccountId > 0 && session.CharacterId > 0;

    private static string SavePath(GameSessionContext session) => Path.Combine(
        FolderHook ?? FolderFor(OperatingSystem.IsWindows() ? null : Environment.GetEnvironmentVariable("STATE_DIRECTORY"), Environment.CurrentDirectory),
        $"{session.AccountId}-{session.CharacterId}.txt");

    /// <summary>The directory of the kept selections.</summary>
    internal static string FolderFor(string? stateDirectory, string currentDirectory) =>
        stateDirectory?.Split(':')[0] is { Length: > 0 } state
            ? Path.Combine(Path.GetFullPath(state), "companion-assignments")
            : Path.Combine(currentDirectory, "data", "companion-assignments");

    public static void Save(GameSessionContext session)
    {
        if (!Enabled(session)) return;
        lock (Gate)
        {
            var path = SavePath(session);
            var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var riding = session.Lieutenants.RidingSlot;
                var bodyguard = session.Lieutenants.BodyguardSlot;
                var slot = riding >= 0 ? riding : bodyguard;
                var mode = riding >= 0 ? "mount" : bodyguard >= 0 ? "bodyguard" : "none";
                File.WriteAllText(temporary, $"{mode}:{slot}");
                File.Move(temporary, path, overwrite: true);
                ConsoleLog.Info($"Game[{session.ConnectionId}] saved companion {mode}:{slot}.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                ConsoleLog.Warning($"Game[{session.ConnectionId}] could not save companion: {ex.Message}");
            }
        }
    }

    public static void Restore(GameSessionContext session)
    {
        if (!Enabled(session)) return;
        lock (Gate)
        {
            try
            {
                var path = SavePath(session);
                if (!File.Exists(path)) return;
                var parts = File.ReadAllText(path).Trim().Split(':');
                if (parts.Length != 2 || !int.TryParse(parts[1], out var slot)) return;
                var entities = LieutenantHouse.SweepEntityIds().ToArray();
                if (slot < 0 || slot >= entities.Length || session.Lieutenants.IsDismissed(slot)) return;
                var entity = entities[slot];
                if (session.Lieutenants.SweepIndex(entity) != slot) return;
                var restored = parts[0] switch
                {
                    "mount" => session.Lieutenants.SelectRiding(entity),
                    "bodyguard" when session.Lieutenants.CharFlagFor(entity) is >= 20 and <= 26 =>
                        session.Lieutenants.AssignBodyguard(entity),
                    _ => false
                };
                if (restored)
                    ConsoleLog.Info($"Game[{session.ConnectionId}] restored companion {parts[0]}:{slot}.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ConsoleLog.Warning($"Game[{session.ConnectionId}] could not restore companion: {ex.Message}");
            }
        }
    }
}
