using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Legacy.Server.Battle;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;
using Legacy.Server.Runtime;
using Legacy.Server.World;

namespace Legacy.Server.Game;

public static class GearSets
{
    public const string ConfigName = "gear-sets.json";
    public const string SelectionFolder = "gear-set-selections";
    public const int BodyPoints = 20;
    public const int CapePoints = 55;
    public const int CommandCooldownMs = 1000;
    internal static Func<long> CommandClock { get; set; } = static () => Environment.TickCount64;

    private const string Command = "!gearset";
    private const string Usage = "Gear sets: attack, defense, life, balance, att def, att life, def life";
    private static readonly string[] Keys = ["attack", "defense", "life", "attack-defense", "attack-life", "defense-life", "balance"];
    private static readonly string[] Parts = ["head", "torso", "arms", "legs", "cape"];
    private static readonly string[] PartLabels = ["Head", "Torso", "Arms", "Legs", "Cape"];

    internal sealed record Settings(string DefaultKey, IReadOnlyDictionary<string, GearStatLine[]> Sets,
        string DataFolder, ClientGearCatalog Gear)
    {
        /// <summary>
        /// Each character's choice by its file's path: read once, then the menu, the notices and the launch take it from here.
        /// </summary>
        public ConcurrentDictionary<string, string> Chosen { get; } = new(StringComparer.Ordinal);
    }

    private static volatile Settings? _settings;
    public static bool Enabled => _settings is not null;

    private sealed class Cooldown { public long Next; }
    private static readonly ConditionalWeakTable<GameSessionContext, Cooldown> Cooldowns = new();

    private sealed class Presentation
    {
        public bool WelcomePending;
        public int SyncedScene;
        public ArenaRoomRegistry.Member? PreparationShown;
    }
    private static readonly ConditionalWeakTable<GameSessionContext, Presentation> Presentations = new();

    /// <summary>Read the optional file beside scene-routes.json, else beside the server itself, once, at town startup.</summary>
    public static void Configure(ServerOptions options, ClientGearCatalog gear)
    {
        _settings = null;
        var path = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(options.SceneRoutesPath))!, ConfigName);
        if (!File.Exists(path))
            path = Path.Combine(AppContext.BaseDirectory, ConfigName);
        if (!File.Exists(path) || ProgressionRules.Retail)
        {
            ConsoleLog.Info($"Gear sets: off ({(ProgressionRules.Retail ? "testing.progression retail" : $"no {ConfigName}")}); each piece keeps its own numbers.");
            return;
        }
        if (options.Testing.GearStats == GearStatsTestingRule.Off || gear.IsEmpty)
        {
            ConsoleLog.Warning("Gear sets: disabled (requires testing.gearStats worn and a loaded gear catalog).");
            return;
        }
        var parent = string.Equals(options.Storage.Provider, "json", StringComparison.OrdinalIgnoreCase)
            ? Path.GetDirectoryName(Path.GetFullPath(options.Storage.Path))!
            : Path.GetDirectoryName(StatusFile.PathFor(options.Testing.StatusFilePath))!;
        try
        {
            _settings = LoadSettings(path, Path.Combine(parent, SelectionFolder), gear);
            if (_settings is { } loaded)
                ConsoleLog.Info($"Gear sets: enabled, default {loaded.DefaultKey}; 7 profiles from {path}; selections in {loaded.DataFolder}.");
            else
                ConsoleLog.Info("Gear sets: disabled in gear-sets.json.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or InvalidOperationException or FormatException or KeyNotFoundException)
        {
            ConsoleLog.Warning($"Gear sets: disabled; config not valid or readable ({ex.Message}).");
        }
    }

    internal static Settings? LoadSettings(string path, string dataFolder, ClientGearCatalog gear)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var root = document.RootElement;
        if (!root.GetProperty("enabled").GetBoolean()) return null;
        var defaultKey = root.GetProperty("default").GetString();
        var objectSets = root.GetProperty("sets");
        if (defaultKey is null || !Keys.Contains(defaultKey, StringComparer.Ordinal) || objectSets.ValueKind != JsonValueKind.Object ||
            objectSets.EnumerateObject().Count() != Keys.Length)
            throw new InvalidDataException("gear-sets.json must define the seven named profiles and a valid default.");
        var sets = new Dictionary<string, GearStatLine[]>(StringComparer.Ordinal);
        foreach (var key in Keys)
        {
            var profile = objectSets.GetProperty(key);
            if (profile.ValueKind != JsonValueKind.Object || profile.EnumerateObject().Count() != Parts.Length)
                throw new InvalidDataException($"Gear set {key} must have head, torso, arms, legs and cape.");
            var rows = new GearStatLine[Parts.Length];
            for (var part = 0; part < rows.Length; part++)
            {
                var numbers = profile.GetProperty(Parts[part]).EnumerateArray().Select(value => value.GetInt32()).ToArray();
                var budget = part == 4 ? CapePoints : BodyPoints;
                // Bounded and nonnegative before summing, including when hand-edited.
                if (numbers.Length != 7 || numbers.Any(value => value < 0 || value > budget) || numbers.Sum() != budget)
                    throw new InvalidDataException($"Gear set {key}/{Parts[part]} needs seven nonnegative integers totalling {budget}.");
                rows[part] = new(numbers[0], numbers[1], numbers[2], numbers[3], numbers[4], numbers[5], numbers[6]);
            }
            sets.Add(key, rows);
        }
        return new(defaultKey, sets, dataFolder, gear);
    }

    // Include creation time so a deleted character's reused ID cannot inherit another character's choice.
    private static string SelectionPath(Settings settings, Character character) =>
        Path.Combine(settings.DataFolder, $"{character.AccountId}-{character.Id}-{character.CreatedAt.UtcDateTime.Ticks}.txt");

    internal static string Selected(Settings settings, Character character)
    {
        var path = SelectionPath(settings, character);
        if (settings.Chosen.TryGetValue(path, out var chosen))
            return chosen;
        var key = settings.DefaultKey;
        try
        {
            var saved = File.ReadAllText(path, Encoding.ASCII).Trim();
            if (settings.Sets.ContainsKey(saved)) key = saved;
            else ConsoleLog.Warning($"Gear sets: invalid selection for character {character.Id}; using {settings.DefaultKey}.");
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            // New or unmigrated character: no file is necessary for the default.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not remembered: the next use reads the file again.
            ConsoleLog.Warning($"Gear sets: could not read selection for character {character.Id}; using {settings.DefaultKey} ({ex.GetType().Name}).");
            return key;
        }
        return settings.Chosen.GetOrAdd(path, key);
    }

    /// <summary>The choice counts from <see cref="Settings.Chosen"/> at once.</summary>
    internal static bool Save(Settings settings, Character character, string key, Func<Action, bool>? authorizeCommit = null)
    {
        if (!settings.Sets.ContainsKey(key) || character.AccountId <= 0 || character.Id <= 0)
            return false;
        var path = SelectionPath(settings, character);
        var before = Selected(settings, character);
        void Choose() => settings.Chosen[path] = key;
        if (authorizeCommit is null) Choose();
        else if (!authorizeCommit(Choose)) return false;
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(settings.DataFolder);
            File.WriteAllText(temporary, key, Encoding.ASCII);
            File.Move(temporary, path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            settings.Chosen.TryUpdate(path, before, key);
            ConsoleLog.Warning($"Gear sets: could not save selection for character {character.Id} ({ex.GetType().Name}).");
            return false;
        }
        finally
        {
            try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    internal sealed record Effective(string Key, GearStatLine[] Pieces, bool[] Worn, GearStatLine Body, GearStatLine Total);

    /// <summary>One calculation for both chat and battle.</summary>
    private static Effective For(Settings settings, Character character, string key)
    {
        ushort[] ids = [character.HeadEquipmentId, character.TorsoEquipmentId, character.ArmsEquipmentId,
            character.LegsEquipmentId, character.CapeEquipmentId];
        var rows = new GearStatLine[Parts.Length];
        var present = new bool[Parts.Length];
        var body = GearStatLine.Zero;
        for (var part = 0; part < Parts.Length; part++)
        {
            present[part] = ids[part] != 0 && settings.Gear.IsWearable(ids[part], (ClientGearCategory)part, character.Gender);
            if (present[part])
                rows[part] = settings.Sets[key][part];
            if (part < 4) body += rows[part];
        }
        return new(key, rows, present, body, body + rows[4]);
    }

    internal static bool TryEffective(Character character, out Effective effective)
    {
        if (_settings is not { } settings)
        {
            effective = null!;
            return false;
        }
        effective = For(settings, character, Selected(settings, character));
        return true;
    }

    private static string Label(string key) => key switch
    {
        "attack" => "Attack",
        "defense" => "Defense",
        "life" => "Life",
        "attack-defense" => "Attack + Defense",
        "attack-life" => "Attack + Life",
        "defense-life" => "Defense + Life",
        _ => "Balance",
    };

    private static string Stats(GearStatLine row) =>
        $"ATK +{row.Attack} | DMG +{row.Damage} | DEF +{row.Defense} | LIFE +{row.Life} | MUSOU +{row.Musou} | SPD +{row.Speed} | JMP +{row.Jump}";

    private static string TotalStats(GearStatLine row) =>
        $"Attack +{row.Attack} | Damage +{row.Damage} | Defense +{row.Defense} | Life +{row.Life} | Musou +{row.Musou} | Speed +{row.Speed} | Jump +{row.Jump}";

    internal static string[] Lines(Effective effective)
    {
        var lines = new List<string>(8) { $"[Gear set] {Label(effective.Key)}" };
        for (var part = 0; part < Parts.Length; part++)
            lines.Add($"{PartLabels[part]}: " + (effective.Worn[part] ? Stats(effective.Pieces[part]) : "Not equipped (0 bonus)"));
        lines.Add("--------------------------------");
        lines.Add($"Total: {TotalStats(effective.Total)}");
        return lines.ToArray();
    }

    // Full names, abbreviations and the previous plus/hyphen syntax are interchangeable.
    internal static string Normalize(string text)
    {
        var words = text.ToLowerInvariant().Replace('+', ' ').Replace('-', ' ').Replace('_', ' ')
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(word => word switch { "att" => "attack", "def" or "defence" => "defense", _ => word });
        var key = string.Join("-", words);
        return key switch
        {
            "all" or "balanced" or "attack-defense-life" => "balance",
            "defense-attack" => "attack-defense",
            "life-attack" => "attack-life",
            "life-defense" => "defense-life",
            _ => key,
        };
    }

    /// <summary>Arm a welcome only for a real login, not a battle-to-town reconnect.</summary>
    internal static void BeginLogin(GameSessionContext session, bool freshLogin)
    {
        Presentations.Remove(session);
        if (Enabled && freshLogin)
            Presentations.GetValue(session, static _ => new Presentation()).WelcomePending = true;
    }

    private static bool HasReply(ReadOnlySpan<byte> request, GameProtocolResult response, GameOpcode opcode,
        bool checkSuccess = true, ushort? task = null)
    {
        // 6819 has no sequence in its request.
        var hasSequence = opcode != GameOpcode.SceneControlReady;
        if (hasSequence && request.Length < 6)
            return false;
        var sequence = hasSequence ? BinaryPrimitives.ReadInt32BigEndian(request[2..]) : 0;
        foreach (var frame in response.Frames)
        {
            if (frame.Delay != TimeSpan.Zero || frame.CanSend is not null)
                continue;
            foreach (var packet in frame.Packets)
            {
                if (packet.Length < 2 || BinaryPrimitives.ReadUInt16BigEndian(packet) != (ushort)opcode)
                    continue;
                if (hasSequence && (packet.Length < 6 || BinaryPrimitives.ReadInt32BigEndian(packet.AsSpan(2)) != sequence))
                    continue;
                if (checkSuccess && (packet.Length < 10 || BinaryPrimitives.ReadInt32BigEndian(packet.AsSpan(6)) != 0))
                    continue;
                if (task is { } id && (packet.Length != WardrobeWireCodec.RosterPacketLength ||
                    BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(10)) != id))
                    continue;
                return true;
            }
        }
        return false;
    }

    /// <summary>Append a native, private status after the successful reply.</summary>
    internal static GameProtocolResult WithStatus(GameSessionContext session, ReadOnlySpan<byte> request,
        GameProtocolResult response, WorldSnapshot world, IGameRepository repository)
    {
        if (_settings is not { } settings || session.AccountId <= 0 || session.CharacterId <= 0 ||
            request.Length < 2 || response.Frames.Count == 0 || session.PendingSceneKey != 0)
            return response;
        var opcode = (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(request);
        if (opcode is not (GameOpcode.GameSync or GameOpcode.SceneControlReady or GameOpcode.Heartbeat or
            GameOpcode.SceneTaskData or GameOpcode.QuestRoomLoadout))
            return response;
        var state = Presentations.GetValue(session, static _ => new Presentation());
        var inTown = world.TryGetScene(session.CurrentSceneKey, out var scene) &&
            scene.Kind is SceneKind.Generic or SceneKind.House;

        // The chat surface may not exist yet at authentication.
        if (state.WelcomePending && opcode == GameOpcode.GameSync && request.Length == 10 &&
            inTown && HasReply(request, response, opcode))
            state.SyncedScene = session.CurrentSceneKey;

        var gearMenu = false;
        if (opcode == GameOpcode.SceneTaskData && request.Length == 13)
        {
            var task = BinaryPrimitives.ReadUInt16BigEndian(request[6..]);
            gearMenu = (task is CityMainCommands.GearTask or WardrobeWireCodec.TaskId) &&
                HasReply(request, response, opcode, task: task);
        }

        var welcome = state.WelcomePending && state.SyncedScene == session.CurrentSceneKey && inTown &&
            session.OutstandingClientScript is null &&
            (gearMenu ||
                (opcode == GameOpcode.SceneControlReady && request.Length == 2 && HasReply(request, response, opcode, false)) ||
                (opcode == GameOpcode.Heartbeat && request.Length == 6 && HasReply(request, response, opcode, false)));

        // 080F follows the room descriptor (080B); at that point Battle Preparations is loading.
        ArenaRoomRegistry.Member? preparation = null;
        if (opcode == GameOpcode.QuestRoomLoadout && request.Length == 10 &&
            session.CurrentSceneKey == ArenaProtocol.RoomSceneKey &&
            ArenaRoomRegistry.TryFind(session, out var room, out var member) &&
            member.Phase == ArenaRoomRegistry.MemberPhase.Described &&
            room.Phase != ArenaRoomRegistry.RoomPhase.Launched &&
            !ReferenceEquals(state.PreparationShown, member) && HasReply(request, response, opcode))
            preparation = member;

        if (!welcome && !gearMenu && preparation is null)
            return response;

        try
        {
            var character = repository.GetCharacter(session.AccountId, session.CharacterId);
            if (character is null)
                return response;
            var effective = For(settings, character, Selected(settings, character));
            var status = $"Currently equipped set: {Label(effective.Key)}.";
            var total = $"Total: {TotalStats(effective.Total)}";
            var lines = new List<string>(7);
            if (welcome) lines.Add("Welcome back to Legacy!");
            lines.Add(status);
            lines.Add(total);
            if (welcome)
                lines.AddRange(["View available gear sets:", "!gearset list",
                    "Switch your gear set:", "!gearset [set name]"]);
            var withNotice = new GameProtocolResult([.. response.Frames,
                GameOutboundFrame.Aggregate(lines.Select(GameControl.BuildNotice).ToArray())]);
            if (welcome) state.WelcomePending = false;
            if (preparation is not null) state.PreparationShown = preparation;
            return withNotice;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or TimeoutException or System.Data.Common.DbException)
        {
            // A presentation failure must not turn an already successful native menu reply into a failure.
            ConsoleLog.Warning($"Game[{session.ConnectionId}] Gear set status unavailable ({ex.GetType().Name}).");
            return response;
        }
    }

    private static GameProtocolResult Notices(params string[] lines) =>
        GameProtocolResult.Aggregate(lines.Select(GameControl.BuildNotice).ToArray());

    /// <summary>
    /// Intercept exact !gearset commands on the Game connection, in town/house or PvP preparation, before normal town/room chat relays.
    /// </summary>
    public static bool TryProcess(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (_settings is not { } settings || session.AccountId <= 0 || session.CharacterId <= 0 ||
            packet.Length < 7)
            return false;
        var opcode = BinaryPrimitives.ReadUInt16BigEndian(packet);
        var roomChannel = opcode is RoomChat.SayRequest or RoomChat.ShoutRequest;
        if ((!roomChannel && opcode is not (TownChat.SayRequest or TownChat.ShoutRequest)) ||
            packet.Length > (roomChannel ? RoomChat.LongestRequest : TownChat.TextBytes + 7) ||
            packet[^1] != 0 || packet[6..^1].IndexOf((byte)0) >= 0)
            return false;
        var text = Encoding.ASCII.GetString(packet[6..^1]).Trim();
        if (!text.StartsWith(Command, StringComparison.OrdinalIgnoreCase) ||
            (text.Length > Command.Length && !char.IsWhiteSpace(text[Command.Length])))
            return false;
        // Swallow the command, never relay it as a normal say/shout, even on refusal.
        var cooldown = Cooldowns.GetOrCreateValue(session);
        var now = CommandClock();
        if (now < cooldown.Next)
        {
            result = Notices("[Gear set] Please wait a second and try again.");
            return true;
        }
        cooldown.Next = now + CommandCooldownMs;

        var hasRoom = ArenaRoomRegistry.TryFind(session, out var room, out var member);
        var preparing = hasRoom && session.CurrentSceneKey == ArenaProtocol.RoomSceneKey &&
            ReferenceEquals(room.World, world) && member.Phase == ArenaRoomRegistry.MemberPhase.Described &&
            room.Phase is ArenaRoomRegistry.RoomPhase.Open or ArenaRoomRegistry.RoomPhase.Countdown;
        var inTown = !hasRoom && !roomChannel && world.TryGetScene(session.CurrentSceneKey, out var scene) &&
            scene.Kind is SceneKind.Generic or SceneKind.House;
        if (session.PendingSceneKey != 0 || session.OutstandingClientScript is not null ||
            (!preparing && !inTown))
        {
            result = Notices("[Gear set] Available in town, your house or PvP Battle Preparations before launch.");
            return true;
        }

        var key = Normalize(text[Command.Length..].Trim());
        if (key is "list" or "help")
        {
            result = Notices(Usage, "Switch your gear set:", "!gearset [set name]", "View your current set:", "!gearset");
            return true;
        }
        if (key.Length != 0 && !settings.Sets.ContainsKey(key))
        {
            result = Notices("[Gear set] Unknown set.", Usage);
            return true;
        }

        var character = repository.GetCharacter(session.AccountId, session.CharacterId);
        if (character is null)
        {
            result = Notices("[Gear set] Character not available.");
            return true;
        }
        if (key.Length == 0)
        {
            result = Notices(Lines(For(settings, character, Selected(settings, character))));
            return true;
        }
        // A countdown can launch on a different thread: membership and phase are checked and the choice is set under the same gate as
        // TryLaunch; the file is written after it.
        var launchWon = false;
        Func<Action, bool>? authorizeCommit = preparing
            ? commit => {
                var committed = ArenaRoomRegistry.TryCommitGearSet(session, room, member, commit);
                launchWon = !committed;
                return committed;
            }
            : null;
        if (!Save(settings, character, key, authorizeCommit))
        {
            result = Notices(launchWon
                ? "[Gear set] The room is no longer preparing. Previous set unchanged."
                : "[Gear set] Could not save your choice. Previous set unchanged.");
            return true;
        }
        ConsoleLog.Info($"Game[{session.ConnectionId}] Gear set: character {character.Id} selected {key}.");
        result = Notices(Lines(For(settings, character, key)));
        return true;
    }
}
