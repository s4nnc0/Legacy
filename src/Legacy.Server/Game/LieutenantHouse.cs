using System.Buffers.Binary;
using System.Text.Json;
using System.Globalization;
using Legacy.Server.Protocol;
using Legacy.Server.World;

namespace Legacy.Server.Game;

/// <summary>Session-owned companion state.</summary>
public sealed class LieutenantHouse
{
    private const ushort SpawnEntityOpcode = 0x680F;

    private static readonly int? ConfiguredEntityId = ReadConfiguredEntityId();

    public bool Owns(int entityId) =>
        SweepIndex(entityId) >= 0 ||
        (ConfiguredEntityId is { } configured && configured == entityId &&
         !SweepEntityIds().Contains(entityId));

    /// <summary>Whether this session actually presented the animal in this scene.</summary>
    public bool IsActiveInScene(int entityId, int sceneKey) =>
        Owns(entityId) &&
        ((ConfiguredEntityId is { } configured && configured == entityId) ||
         SceneEntityIds(sceneKey).Contains(entityId));


    /// <summary>The values behind the lieutenants.</summary>
    private static class Knobs
    {
        internal static readonly Dictionary<string, string> Defaults = Build();

        private static Dictionary<string, string> Build() => new(StringComparer.Ordinal)
        {
            ["LEGACY_LTIDS"] = "0x03000000,0x03000001,0x03000002,0x03000003,0x03000004,0x03000005,0x03000006",
            ["LEGACY_LTSWEEP"] = "154,155,156,157,158,159,160",
            ["LEGACY_LTFLAGSWEEP"] = "20,21,4,5,24,7,26",
            ["LEGACY_LTCHARSWEEP"] = "590,591,592,593,594,595,596",
            ["LEGACY_LTACTSWEEP"] = "15,15,15,15,15,15,15",
            ["LEGACY_LTCHARFLAG"] = "20",
            ["LEGACY_LTCLICK"] = "1",
            ["LEGACY_LTSWALLOW"] = "1",
            ["LEGACY_LTMOUNT"] = "0x04000100",
            ["LEGACY_LTHOUSE"] = "Tiger,Wolf,Bear,Panda,Fox,Deer,Elephant",
            // Which of them are Riding Lieutenants.
            ["LEGACY_LTRIDING"] = "Tiger,Wolf,Elephant",
            ["LEGACY_LTHOUSESCENE"] = "0x01000001",
            ["LEGACY_LTMENU"] = "1",
            ["LEGACY_LTROSTER"] = "1"
        };
    }

    /// <summary>One knob's value.</summary>
    private static string? Setting(string variable)
    {
        var raw = Environment.GetEnvironmentVariable(variable);
        if (!string.IsNullOrWhiteSpace(raw))
            return raw;
        return Knobs.Defaults.TryGetValue(variable, out var value) ? value : null;
    }

    private static readonly int[] SweepActions = ReadSweep();

    private static int[] ReadSweep() => ReadNamedSweep("LEGACY_LTSWEEP");

    private static int[] ReadNamedSweep(string variable)
    {
        var raw = Setting(variable);
        if (string.IsNullOrWhiteSpace(raw)) return [];
        var list = new List<int>();
        foreach (var part in raw.Split(','))
        {
            if (int.TryParse(part.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) &&
                v >= 0 && v <= 65535)
            {
                list.Add(v);
            }
        }
        return [.. list];
    }

    private const int SweepBase = 0x0300F000;

    private static readonly int[] SweepClasses = ReadNamedSweep("LEGACY_LTCLASSSWEEP");

    private static readonly int[] ExplicitIds = ReadIdList("LEGACY_LTIDS");

    private static int[] ReadIdList(string variable)
    {
        var raw = Setting(variable);
        if (string.IsNullOrWhiteSpace(raw))
            return [];
        var list = new List<int>();
        foreach (var part in raw.Split(','))
        {
            var t = part.Trim();
            var hex = t.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
            if (hex
                ? int.TryParse(t[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v)
                : int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out v))
            {
                list.Add(v);
            }
        }
        return [.. list];
    }

    public static int SweepEntityId(int i)
    {
        if (i < ExplicitIds.Length)
            return ExplicitIds[i];
        var cls = i < SweepClasses.Length ? SweepClasses[i] : 3;
        return (cls << 24) | 0x0000F000 | i;
    }

    private static readonly int[] SweepCharacterIds = ReadNamedSweep("LEGACY_LTCHARSWEEP");

    public int CharacterIdFor(int entityId)
    {
        var i = SweepIndex(entityId);
        return i >= 0 && i < SweepCharacterIds.Length ? SweepCharacterIds[i] : Kind();
    }

    public static byte CharFlag() => (byte)ReadList("LEGACY_LTCHARFLAG", [2], 1)[0];

    public static IReadOnlyList<string> HouseLieutenants()
    {
        var raw = Setting("LEGACY_LTHOUSE");
        if (string.IsNullOrWhiteSpace(raw)) return [];
        return raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    private static readonly int[] SweepCharFlags = ReadNamedSweep("LEGACY_LTFLAGSWEEP");

    public byte CharFlagFor(int entityId)
    {
        var i = SweepIndex(entityId);
        return i >= 0 && i < SweepCharFlags.Length ? (byte)SweepCharFlags[i] : CharFlag();
    }

    public static IEnumerable<int> SweepEntityIds()
    {
        for (var i = 0; i < SweepActions.Length; i++)
            yield return SweepEntityId(i);
    }

    private static int HouseScene()
    {
        var raw = Setting("LEGACY_LTHOUSESCENE");
        if (string.IsNullOrWhiteSpace(raw)) return 0;
        var text = raw.Trim();
        var hex = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        return int.TryParse(
            hex ? text[2..] : text,
            hex ? NumberStyles.HexNumber : NumberStyles.Integer,
            CultureInfo.InvariantCulture,
            out var value) ? value : 0;
    }

    public static int SlotsInScene(int sceneKey)
    {
        if (SweepActions.Length == 0) return 0;
        var house = HouseScene();
        if (house == 0 || sceneKey == house) return SweepActions.Length;
        return LEGACY_LTFOLLOW();
    }

    private static int LEGACY_LTFOLLOW()
    {
        var raw = Setting("LEGACY_LTFOLLOW");
        return int.TryParse(raw, out var v) && v > 0 ? Math.Min(v, SweepActions.Length) : 0;
    }

    private int _repositionTick;
    private int _repositionSequence = 0x71000000;

    public bool ShouldReposition()
    {
        if (SweepActions.Length == 0)
            return false;
        if (ReadList("LEGACY_LTREPOS", [1], 1)[0] == 0)
            return false;
        return (++_repositionTick & 7) == 0;
    }

    public int NextRepositionSequence() => _repositionSequence++;

    public int SweepIndex(int entityId)
    {
        if (entityId == CompanionEntityId)
        {
            return CompanionSlot;
        }
        if (entityId == WaitingEntityId && _waitingSlot >= 0)
            return _waitingSlot;
        for (var i = 0; i < SweepActions.Length; i++)
        {
            if (SweepEntityId(i) == entityId)
                return IsDismissed(i) ? -1 : i;
        }
        return -1;
    }

    public const int CompanionEntityId = 0x04000100;

    private int _bodyguardSlot = -1;
    private int _ridingSlot = -1;

    public const int WaitingEntityId = 0x0B000300;

    private int _waitingSlot = -1;

    public int WaitingSlot => _waitingSlot;

    public void StandDown(int slot)
    {
        if (slot < 0 || slot >= SweepActions.Length || IsDismissed(slot))
            return;
        _waitingSlot = slot;
    }

    public void ClearWaiting() => _waitingSlot = -1;

    public int BodyguardSlot => _bodyguardSlot;
    public int RidingSlot => _ridingSlot;
    public int CompanionSlot => _ridingSlot >= 0 ? _ridingSlot : _bodyguardSlot;

    public bool AssignBodyguard(int entityId)
    {
        var slot = SweepIndex(entityId);
        if (slot < 0) return false;
        _bodyguardSlot = slot;
        _ridingSlot = -1;
        if (_waitingSlot == slot) _waitingSlot = -1;
        return true;
    }

    public bool SelectRiding(int entityId)
    {
        var slot = SweepIndex(entityId);
        if (slot < 0 || !IsRidingLieutenant(entityId))
            return false;
        _ridingSlot = slot;
        _bodyguardSlot = -1;
        if (_waitingSlot == slot) _waitingSlot = -1;
        return true;
    }

    public void ClearRiding() => _ridingSlot = -1;

    private readonly HashSet<int> Dismissed = [];

    public bool Dismiss(int entityId)
    {
        var slot = SweepIndex(entityId);
        if (slot < 0) return false;
        Dismissed.Add(slot);
        if (_bodyguardSlot == slot) _bodyguardSlot = -1;
        if (_ridingSlot == slot) _ridingSlot = -1;
        if (_waitingSlot == slot) _waitingSlot = -1;
        return true;
    }

    // testing.progression retail: a slot the character has not hired is absent from the House roster (Scenario.RetailHouse).
    public bool IsDismissed(int slot) => Legacy.Server.Configuration.ProgressionRules.Retail
        ? !Legacy.Server.Game.Scenario.RetailHouse.IsHired(slot) || Dismissed.Contains(slot) : Dismissed.Contains(slot);


    private int _farewellEntityId;
    private int? _farewellRequestSequence;
    private int? _lastFarewellSequence;

    public void Reset()
    {
        _bodyguardSlot = -1;
        _ridingSlot = -1;
        _waitingSlot = -1;
        _farewellEntityId = 0;
        _farewellRequestSequence = null;
        _lastFarewellSequence = null;
        _repositionTick = 0;
        _repositionSequence = 0x71000000;
        Dismissed.Clear();
    }

    /// <summary>
    /// The animal being said goodbye to, from the moment the farewell is shown until the client reports the dialogue closed on 9:31.
    /// </summary>
    public void BeginFarewell(int entityId, int? requestSequence = null)
    {
        _farewellEntityId = Owns(entityId) ? entityId : 0;
        _farewellRequestSequence = requestSequence;
    }

    public void ClearFarewell()
    {
        _farewellEntityId = 0;
        _farewellRequestSequence = null;
    }

    public bool CanConfirmFarewell(int sequence) => _farewellEntityId != 0 &&
        (!_farewellRequestSequence.HasValue || unchecked(sequence - _farewellRequestSequence.Value) > 0) &&
        (!_lastFarewellSequence.HasValue || unchecked(sequence - _lastFarewellSequence.Value) > 0);

    public bool TryTakeFarewell(byte slot, int sequence, int sceneKey, out int entityId)
    {
        entityId = 0;
        if (!CanConfirmFarewell(sequence))
            return false;
        _lastFarewellSequence = sequence;
        if (_farewellEntityId == 0 || SweepIndex(_farewellEntityId) != slot ||
            !IsActiveInScene(_farewellEntityId, sceneKey))
            return false;
        entityId = TakeFarewell();
        return true;
    }

    /// <summary>The animal a farewell panel is currently open for, or zero.</summary>
    public int FarewellEntityId => _farewellEntityId;

    public bool IsSayingFarewell(int entityId) =>
        _farewellEntityId != 0 && _farewellEntityId == entityId;

    /// <summary>Takes the animal that was being said goodbye to, if any, and forgets it.</summary>
    public int TakeFarewell()
    {
        var entityId = _farewellEntityId;
        ClearFarewell();
        return entityId;
    }

    public void ClearBodyguard() => _bodyguardSlot = -1;

    public IReadOnlyList<int> SceneEntityIds(int sceneKey)
    {
        var slots = SlotsInScene(sceneKey);
        var list = new List<int>(slots + 1);
        for (var i = 0; i < slots; i++)
        {
            if (!IsDismissed(i))
                list.Add(SweepEntityId(i));
        }
        var house = HouseScene();
        var outside = house == 0 || sceneKey != house;
        if (CompanionSlot >= 0 && outside)
            list.Add(CompanionEntityId);
        if (_waitingSlot >= 0 && outside)
            list.Add(WaitingEntityId);
        return list;
    }

    public IEnumerable<byte[]> InitialMotionPackets(SceneSpawn spawn, int sceneKey = 0)
    {
        foreach (var entityId in SceneEntityIds(sceneKey))
            yield return InitialMotionPacketFor(entityId, spawn);
    }

    public byte[] InitialMotionPacketFor(int entityId, SceneSpawn at)
    {
        var w = new NetworkPacketWriter();
        w.WriteUInt16(MotionOpcode);
        w.WriteInt32(entityId);
        w.WriteInt16((short)Math.Clamp((int)at.X + XOffsetFor(entityId), short.MinValue, short.MaxValue));
        w.WriteInt16(at.Z);
        w.WriteByte(at.Height);
        w.WriteByte(at.Heading);
        // 680E's final field is movement speed.
        w.WriteUInt16(0);
        return w.ToArray();
    }

    private const ushort MotionOpcode = 0x680E;

    public IReadOnlyList<int> InteractionTargets(int sceneKey = 0)
    {
        if (SweepActions.Length == 0 || ReadList("LEGACY_LTCLICK", [1], 1)[0] == 0)
            return [];
        return SceneEntityIds(sceneKey);
    }

    public short? InteractionTask() => InteractionTaskFor(-1);

    private static readonly int[] SweepTasks = ReadNamedSweep("LEGACY_LTTASKSWEEP");

    public short? InteractionTaskFor(int entityId)
    {
        var i = SweepIndex(entityId);
        var v = i >= 0 && i < SweepTasks.Length
            ? SweepTasks[i]
            : ReadList("LEGACY_LTTASK", [-1], 1)[0];
        return v is >= 0 and <= 489 ? (short)v : null;
    }

    public byte[]? PanelPayloadFor(int entityId)
    {
        var sweep = Setting("LEGACY_LTPANELSWEEP");
        var text = Setting("LEGACY_LTPANELDATA");
        if (!string.IsNullOrWhiteSpace(sweep))
        {
            var parts = sweep.Split(';', StringSplitOptions.TrimEntries);
            var i = SweepIndex(entityId);
            if (i >= 0 && i < parts.Length)
                text = parts[i];
        }
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var hex = text.Replace(" ", string.Empty).Replace("-", string.Empty);
        if (hex.Length % 2 != 0)
            return null;
        var bytes = new byte[hex.Length / 2];
        for (var i = 0; i < bytes.Length; i++)
        {
            if (!byte.TryParse(hex.AsSpan(i * 2, 2), System.Globalization.NumberStyles.HexNumber, null, out bytes[i]))
                return null;
        }
        return bytes;
    }

    /// <summary>Whether a click on an animal opens its menu.</summary>
    public static bool ShowMenu() =>
        Setting("LEGACY_LTMENU") is { } raw &&
        raw.Trim() is not ("" or "0");

    /// <summary>Action the animal holds while the farewell is on screen.</summary>
    public static byte FarewellAction() =>
        (byte)ReadList("LEGACY_LTBYEACT", [15], 1)[0];

    /// <summary>Roster position of the animal.</summary>
    public static byte SlotForName(string name)
    {
        var roster = HouseLieutenants();
        for (var i = 0; i < roster.Count; i++)
        {
            if (string.Equals(roster[i], name, StringComparison.OrdinalIgnoreCase))
                return (byte)i;
        }
        return 0;
    }

    /// <summary>Species byte for the Status record.</summary>
    public static byte SpeciesKindForName(string name)
    {
        var roster = HouseLieutenants();
        for (var i = 0; i < roster.Count; i++)
        {
            if (!string.Equals(roster[i], name, StringComparison.OrdinalIgnoreCase)) continue;
            var flags = ReadNamedSweep("LEGACY_LTFLAGSWEEP");
            if (i >= flags.Length) return 0;
            var flag = flags[i];
            var species = flag is >= 20 and <= 26 ? flag - 20
                        : flag is >= 2 and <= 8 ? flag - 2
                        : -1;
            return species < 0 ? (byte)0 : (byte)(species + 2);
        }
        return 0;
    }

    public static bool IsHouse(int sceneKey)
    {
        var house = HouseScene();
        return house != 0 && sceneKey == house;
    }

    // Every row is a command id from the client's own registry, and each is also the task the client runs when the row is picked - the two
    // are the same number.
    private const ushort Status = 174;
    private const ushort Appoint = 309; // Assign Bodyguard
    private const ushort Wait = 310; // Return the selected companion to its House role
    private const ushort DismissCommand = 312;
    private const ushort Ride = 399; // Select the riding lieutenant; comma mounts/dismounts

    /// <summary>The rows the click menu shows for one animal.</summary>
    public bool IsRidingLieutenant(int entityId)
    {
        if (!Owns(entityId) || CharFlagFor(entityId) is not (>= 20 and <= 26) ||
            FaceFor(entityId) is not (154 or 155 or 160))
            return false;
        var riding = Setting("LEGACY_LTRIDING");
        if (string.IsNullOrWhiteSpace(riding))
            return false;
        var name = NameFor(entityId);
        foreach (var entry in riding.Split(
                     ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (string.Equals(entry, name, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public IReadOnlyList<ushort> MenuRowsFor(int entityId, int sceneKey = 0)
    {
        if (!IsActiveInScene(entityId, sceneKey))
            return [];
        var tamed = CharFlagFor(entityId) is >= 20 and <= 26;
        if (IsHouse(sceneKey))
        {
            var rows = new List<ushort> { Status };
            if (tamed)
                rows.Add(Appoint);
            if (IsRidingLieutenant(entityId))
                rows.Add(Ride);
            if (CompanionSlot >= 0 && SweepIndex(entityId) == CompanionSlot)
                rows.Add(Wait);
            rows.Add(DismissCommand);
            return rows;
        }
        // Both Ride and Wait use the native House/Garden selector initializer.
        return [Status];
    }

    // Native comma mounting is independent of the House appointment label: either companion role may supply a ready, physically eligible
    // animal outside House.
    public int MountTargetFor(int sceneKey) =>
        CompanionSlot >= 0 && !IsHouse(sceneKey) && IsRidingLieutenant(CompanionEntityId)
            ? CompanionEntityId : 0;

    /// <summary>Whether the House roster is padded to the native slot count with the 0xFF empty marker.</summary>
    public static bool PadRosterSlots =>
        Environment.GetEnvironmentVariable("LEGACY_LTPADROSTER") == "1";

    public static bool SwallowUnknown() =>
        SweepActions.Length > 0 && ReadList("LEGACY_LTSWALLOW", [1], 1)[0] != 0;

    public IEnumerable<byte[]> SweepSpawns(int sceneKey = 0)
    {
        foreach (var entityId in SceneEntityIds(sceneKey))
        {
            var w = new NetworkPacketWriter();
            w.WriteUInt16(SpawnEntityOpcode);
            w.WriteInt32(entityId);
            yield return w.ToArray();
        }
    }

    private static readonly int[] SweepActionBytes = ReadNamedSweep("LEGACY_LTACTSWEEP");

    private static readonly (char Record, int Offset) PokeTarget = ReadPokeTarget();

    private static readonly int[] PokeValues = ReadNamedSweep("LEGACY_LTPOKEVALS");

    private static readonly int[] PokeOffsets = ReadNamedSweep("LEGACY_LTPOKEOFFS");

    private static (char, int) ReadPokeTarget()
    {
        var raw = Setting("LEGACY_LTPOKE");
        if (string.IsNullOrWhiteSpace(raw))
            return ('\0', -1);
        var parts = raw.Split(':');
        if (parts.Length != 2 || parts[0].Length != 1)
            return ('\0', -1);
        var kind = char.ToLowerInvariant(parts[0][0]);
        if (kind is not ('i' or 'a'))
            return ('\0', -1);
        if (parts[1].Trim() == "*")
            return (kind, -1);
        return int.TryParse(parts[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var off) &&
            off >= 0
            ? (kind, off)
            : ('\0', -1);
    }

    public bool TryPoke(char record, int entityId, out int offset, out byte value)
    {
        offset = 0;
        value = 0;
        if (PokeTarget.Record != record)
            return false;
        var i = SweepIndex(entityId);
        if (i < 0)
            return false;
        if (PokeOffsets.Length > 0)
        {
            if (i >= PokeOffsets.Length)
                return false;
            offset = PokeOffsets[i];
            value = (byte)ReadList("LEGACY_LTPOKEVAL", [255], 1)[0];
            return true;
        }
        if (PokeTarget.Offset < 0 || i >= PokeValues.Length)
            return false;
        offset = PokeTarget.Offset;
        value = (byte)PokeValues[i];
        return true;
    }

    public void ApplyPoke(char record, int entityId, byte[] data)
    {
        if (TryPoke(record, entityId, out var offset, out var value) && offset < data.Length)
            data[offset] = value;
    }

    public byte ActionFor(int entityId)
    {
        if (IsSayingFarewell(entityId))
            return FarewellAction();
        var i = SweepIndex(entityId);
        return i >= 0 && i < SweepActionBytes.Length ? (byte)SweepActionBytes[i] : Action();
    }

    public int FaceFor(int entityId)
    {
        var i = SweepIndex(entityId);
        return i >= 0 ? SweepActions[i] : ReadList("LEGACY_LTFACE", [0], 1)[0];
    }

    public string NameFor(int entityId)
    {
        var i = SweepIndex(entityId);
        if (i < 0)
            return EntityName();
        var roster = HouseLieutenants();
        if (roster.Count > i && !string.IsNullOrWhiteSpace(roster[i]))
            return roster[i].Trim();
        if (SweepTasks.Length > 0 && i < SweepTasks.Length)
            return $"k{SweepTasks[i]:000}";
        if (SweepCharacterIds.Length > 0 && i < SweepCharacterIds.Length)
            return $"n{SweepCharacterIds[i]:000}";
        if (SweepClasses.Length > 0 && i < SweepClasses.Length)
            return $"c{SweepClasses[i]:000}";
        if (SweepCharFlags.Length > 0 && i < SweepCharFlags.Length)
            return $"f{SweepCharFlags[i]:000}";
        if (PokeOffsets.Length > 0 && i < PokeOffsets.Length)
            return $"o{PokeOffsets[i]:000}";
        if (PokeTarget.Offset >= 0 && i < PokeValues.Length)
            return $"p{PokeValues[i]:000}";
        return i < SweepActionBytes.Length
            ? $"a{SweepActionBytes[i]:000}"
            : $"t{SweepActions[i]:000}";
    }

    /// <summary>
    /// Sideways offset applied to an animal's spawn so the roster stands in a line and a follower keeps behind the player rather than
    /// inside them.
    /// </summary>
    public short XOffsetFor(int entityId)
    {
        if (!Owns(entityId))
            return 0;
        if (entityId == CompanionEntityId || entityId == WaitingEntityId)
            return -30;
        var i = SweepIndex(entityId);
        return i >= 0 ? (short)(-90 + i * 60) : (short)0;
    }

    public static bool TryBuildSpawn(out byte[] packet)
    {
        if (ConfiguredEntityId is not { } entityId)
        {
            packet = [];
            return false;
        }

        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(SpawnEntityOpcode);
        writer.WriteInt32(entityId);
        packet = writer.ToArray();
        return true;
    }

    private static int? ReadConfiguredEntityId()
    {
        var raw = Setting("LEGACY_LT");
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var trimmed = raw.Trim();
        if (trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed[2..];

        return int.TryParse(
            trimmed,
            NumberStyles.HexNumber,
            CultureInfo.InvariantCulture,
            out var entityId) && entityId != 0
            ? entityId
            : null;
    }

    private const ushort LieutenantRecordOpcode = 0x0921;

    private static readonly int? ConfiguredActorId = ReadActorId();

    public static bool TryBuildLieutenantRecord(out byte[] packet)
    {
        if (ConfiguredActorId is not { } actorId)
        {
            packet = [];
            return false;
        }

        var name = ActorName(actorId);
        var record = new NetworkPacketWriter();
        record.WriteNullTerminatedUtf8(name.Length > 30 ? name[..30] : name);
        record.WriteUInt16(1);
        record.WriteInt32(actorId);
        record.WriteInt32(0);
        record.WriteInt32(0);
        record.WriteUInt16(0);
        record.WriteUInt16(0);
        var body = record.ToArray();

        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(LieutenantRecordOpcode);
        writer.WriteInt32(0);
        writer.WriteInt32(0); // Status, must be >= 0
        writer.WriteUInt16(checked((ushort)body.Length));
        writer.WriteBytes(body);
        packet = writer.ToArray();
        return true;
    }

    private static string ActorName(int actorId) => actorId switch
    {
        590 => "Wild Tiger",
        591 => "Wild Wolf",
        592 => "Wild Bear",
        593 => "Lost Panda",
        594 => "Wild Fox",
        595 => "Wild Deer",
        596 => "Wild Elephant",
        597 => "Wild Horse",
        _ => $"Lieutenant {actorId}"
    };

    private static int? ReadActorId()
    {
        var raw = Setting("LEGACY_LT9");
        return !string.IsNullOrWhiteSpace(raw) &&
               int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) &&
               id > 0
            ? id
            : null;
    }

    public byte[] BuildSafeAppearance(int entityId)
    {
        var data = new byte[31];
        var creatureType = FaceFor(entityId);
        var g = ReadList("LEGACY_LTGEAR", [0, 0, 0, 0, 0, 0], 6);
        var body = BodyModelFor(creatureType);
        if (body != 0)
            g[0] = body;

        for (var i = 0; i < 6; i++)
        {
            var slot = g[i] == 0 ? 0xFFFF : g[i];
            data[i * 2] = (byte)(slot >> 8);
            data[i * 2 + 1] = (byte)slot;
        }
        data[14] = (byte)(creatureType & 0xFF);
        data[15] = (byte)((creatureType >> 8) & 0xFF);
        var look = ReadList("LEGACY_LTLOOK", [0, 0, 0, 0, 0, 0, 0, 0], 8);
        data[17] = (byte)look[0];
        data[18] = (byte)look[1];
        var creature = creatureType;
        data[19] = (byte)(creature >> 8); data[20] = (byte)creature; // Face / creature id
        data[21] = (byte)(look[3] >> 8); data[22] = (byte)look[3];
        data[23] = MotionSetFor(creature);
        data[24] = (byte)(look[5] >> 8); data[25] = (byte)look[5];
        data[26] = (byte)(look[6] >> 8); data[27] = (byte)look[6];
        data[28] = (byte)(look[7] >> 8); data[29] = (byte)look[7];
        ApplyPoke('a', entityId, data);
        Console.WriteLine(
            $"[trace] appearance 0x{entityId:X8} slot={SweepIndex(entityId)} creature={creatureType} " +
            $"body={body} = {Convert.ToHexString(data)}");

        return data;
    }

    private static readonly ushort[] BodyModels =
    [
          73,   73,  433,  434,  435,  436,  437,  438,  439,  440,  441,  442,  443,  444,  445,  446,  447,  448,  449,  450,
         451,  452,  453,  454,  455,  456,  457,  458,  459,  460,  461,  462,  463,  464,  465,  466,  467,  468,  469,  470,
         471,  472,  473,  474,  475,  476,  477,  478,  479,  480,  481,  482,  483,  484,  485,  486,  487,  488,  489,  490,
         491,  492,  500,  495,  494,  493,  501,  496,  504,  502,  497,  501,  496,  503,  498,  500,  495,  494,  493,  465,
         501,  505,  493,  497,  504,  450,  450,  450,  450,  450,  450,  450,  450,  450,  450,  450,  450,  450,  450,  450,
         450,  450,  450,  450,  450,  450,  450,  450,  450,  506,  507,  508,  509,  510,  511,  512,    0,    0,    0,    0,
           0,    0,  512,    0,    0,    0,    0,    0,    0,    0,    0,    0,   73,   73,    0,    0,    0,    0,  497,    0,
           0,    0,    0,    0,    0,    0,    0,    0,    0,    0,    0,    0,    0,    0,  506,  507,  508,  509,  510,  511,
         512,  512,  494,  495,  494,  530,  531,  532,  533,  530,  505,  505,  505,  505,  505,  492,  492,  492,  492,  492,
         492,  492,  492,  492,  492,  492,  492,  492,  492,  492,  492,  492,  492,  492,  492,  492,  492,  492,  492,  492,
         492,  492,  492,  492,  492,  492,  492,  492,  492,  492,  492,  492,  492,  492,  492
    ];

    public static ushort BodyModelFor(int creature)
    {
        var forced = ReadList("LEGACY_LTBODY", [-1], 1)[0];
        if (forced >= 0)
            return (ushort)forced;
        if (creature < 0 || creature >= BodyModels.Length)
            return 0;
        return BodyModels[creature];
    }

    private static readonly byte[] MotionSets =
    [
        255, 255,   0,   1,   2,   3,   4,   5,   6,   7,   8,   9,  10,  11,  12,  13,  14,  15,  16,  17,
         18,  19,  20,  21,  22,  23,  24,  25,  26,  27,  28,  29,  30,  31,  32,  33,  34,  35,  36,  37,
         38,  39,  40,  41,  42,  43,  44,  45,  46,  47, 150, 151,  47,  47,  47,  47,  47,  47,  47,  47,
         47,  47, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
        255, 255, 255, 255, 255,  68,  68,  67,  68, 255,  68,  68,  68,  67,  77,  68,  69,  73,  70,  72,
         74,  77,  78,  76,  79,  71,  70,  67,  67,  61,  62,  63,  64,  65,  66, 140, 255, 255, 255, 255,
        255, 255, 140, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
        255, 255, 255, 255, 255, 195, 255, 255, 194, 255, 255, 192, 255, 193,  61,  62,  63,  64,  65,  66,
        140, 140, 255, 255, 255, 182, 183, 184, 185, 182, 255, 255, 255, 255, 255,  47,  47,  47,  47,  47,
         47,  47,  47,  47,  47,  47,  47,  47,  47,  47,  47,  47,  47,  47,  47,  47,  47,  47,  47,  47,
         47,  47,  47,  47,  47,  47,  47,  47,  47,  47,  47,  47,  47,  47,  47
    ];

    public static byte MotionSetFor(int creature)
    {
        var forced = ReadList("LEGACY_LTMOTION", [-1], 1)[0];
        if (forced >= 0)
            return (byte)Math.Min(forced, 255);
        if (creature < 0 || creature >= MotionSets.Length)
            return 0;
        var motion = MotionSets[creature];
        return motion == 255 ? (byte)0 : motion;
    }

    private static int[] ReadList(string variable, int[] fallback, int count)
    {
        var raw = Setting(variable);
        if (string.IsNullOrWhiteSpace(raw))
            return fallback;

        var parts = raw.Split(',');
        var value = (int[])fallback.Clone();
        for (var i = 0; i < parts.Length && i < count; i++)
        {
            if (int.TryParse(parts[i].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) &&
                v >= 0 && v <= 2334)
            {
                value[i] = v;
            }
        }
        return value;
    }

    public static string EntityName()
    {
        var raw = Setting("LEGACY_LTNAME");
        if (!string.IsNullOrWhiteSpace(raw))
            return raw.Trim();
        var face = ReadList("LEGACY_LTFACE", [0], 1)[0];
        return face switch
        {
            109 => "Tiger",
            110 => "Wolf",
            111 => "Bear",
            112 => "Panda",
            113 => "Fox",
            114 => "Deer",
            _ => $"Creature {face}"
        };
    }

    public static byte Variant()
    {
        var v = ReadList("LEGACY_LTVAR", [0], 1)[0];
        return (byte)(v < 0 || v > 255 ? 0 : v);
    }

    public static byte Action() => (byte)ReadList("LEGACY_LTACT", [0], 1)[0];

    public static byte Action2() => (byte)ReadList("LEGACY_LTACT2", [0], 1)[0];

    public static ushort Kind() => (ushort)ReadList("LEGACY_LTKIND", [0], 1)[0];

    public static byte CharFlag2() => (byte)ReadList("LEGACY_LTFLAG2", [0], 1)[0];

    private const ushort PlaceInZoneOpcode = 0x0B10;

    public static bool TryBuildPlaceInZone(out byte[] packet)
    {
        if (ReadList("LEGACY_LTZONE", [0], 1)[0] == 0)
        {
            packet = [];
            return false;
        }

        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(PlaceInZoneOpcode);
        writer.WriteInt32(0);
        writer.WriteInt32(0);

        if (ReadList("LEGACY_LTZONE", [0], 1)[0] >= 2)
        {
            writer.WriteByte(0);
            writer.WriteByte(0);
            var blob = ReadBytes("LEGACY_LTZONEBLOB", 13);
            writer.WriteBytes(blob);
            writer.WriteUInt16(0);
            writer.WriteByte(0xFF); // The client's own default for this field
            writer.WriteByte(0); // Name-record count; 0 skips the list
            writer.WriteByte(0);
        }
        packet = writer.ToArray();
        return true;
    }

    private static byte[] ReadBytes(string variable, int fallbackLength)
    {
        var raw = Setting(variable);
        if (string.IsNullOrWhiteSpace(raw))
            return new byte[fallbackLength];
        try
        {
            return Convert.FromHexString(raw.Trim());
        }
        catch (FormatException)
        {
            return new byte[fallbackLength];
        }
    }
}
