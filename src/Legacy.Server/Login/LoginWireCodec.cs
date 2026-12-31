using System.Buffers.Binary;
using System.Net;
using Legacy.Server.Domain;
using Legacy.Server.Protocol;

namespace Legacy.Server.Login;

public sealed record LoginPresentation(
    byte ScenarioId,
    byte WorldId,
    IPAddress AdvertisedGameAddress,
    ushort GamePort,
    string Notice,
    string LauncherManifestUrl);

public sealed class LoginWireCodec
{
    public const int CharacterSlotCount = 5;
    public const int EmptySlotIdBase = 0x7F000001;
    public const int CharacterCreationRecordLength = 70;
    private const int CharacterSlotDescriptorDataLength = 231;
    private const int CharacterPrimaryRecordLength = 55;
    private const int CharacterExtensionRecordLength = 176;
    private const int CharacterStatusExtensionTrailerLength = 3;
    private const int CharacterNameFieldLength = 31;
    private const int ServerListDataLength = 1404;
    private readonly LoginPresentation _presentation;

    public LoginWireCodec(LoginPresentation presentation)
    {
        ArgumentNullException.ThrowIfNull(presentation);
        // Scenario 10: only under testing.progression retail, which ServerOptions checks before this codec is built
        // (Game.Scenario.ScenarioTen).
        if (presentation.ScenarioId == Legacy.Server.Game.Scenario.ScenarioTen.ScenarioId) { if (presentation.WorldId is < 1 or > 8) throw new ArgumentOutOfRangeException(nameof(presentation)); } else
        if (presentation.ScenarioId is < 1 or > 9 || presentation.WorldId is < 1 or > 8)
            throw new ArgumentOutOfRangeException(nameof(presentation));
        if (presentation.AdvertisedGameAddress.AddressFamily !=
            System.Net.Sockets.AddressFamily.InterNetwork)
        {
            throw new ArgumentException("The login protocol requires an IPv4 game address.", nameof(presentation));
        }
        _presentation = presentation;
    }

    public static void WriteOpcode(NetworkPacketWriter writer, LoginOpcode opcode)
        => writer.WriteUInt16((ushort)opcode);

    public byte[] BuildConnectionProbe(int sequence)
    {
        var writer = Begin(LoginOpcode.ConnectionProbe, sequence);
        writer.WriteInt32(0);
        return writer.ToArray();
    }

    public byte[] BuildAccountLogin(
        int sequence,
        int result,
        IReadOnlyList<Character> characters,
        bool eulaAccepted,
        ISet<int> advertisedSlotIds)
    {
        var writer = Begin(LoginOpcode.AccountLogin, sequence);
        writer.WriteInt32(result);
        if (result < 0)
            return writer.ToArray();

        writer.WriteByte(CharacterSlotCount);
        writer.WriteByte(0);
        var descriptors = BuildSlotDescriptors(characters, eulaAccepted, advertisedSlotIds);
        writer.WriteUInt16(checked((ushort)descriptors.Length));
        writer.WriteBytes(descriptors);
        return writer.ToArray();
    }

    public byte[] BuildServerList(int sequence)
    {
        // Retail with scenario 10: World Selection with the client's eleven scenarios, scenario 10 open (WorldSelection).
        if (WorldSelection.Uses(_presentation)) return WorldSelection.BuildServerList(_presentation, sequence);
        var writer = Begin(LoginOpcode.ServerList, sequence);
        writer.WriteInt32(1);
        writer.WriteByte(1);
        var data = BuildServerListData();
        writer.WriteUInt16(checked((ushort)data.Length));
        writer.WriteBytes(data);
        return writer.ToArray();
    }

    public byte[] BuildNotice(int sequence)
    {
        var writer = Begin(LoginOpcode.LoginNotice, sequence);
        writer.WriteInt32(0);
        writer.WriteInt32(0);
        writer.WriteNullTerminatedUtf8(_presentation.Notice);
        writer.WriteInt32(0);
        return writer.ToArray();
    }

    public byte[] BuildCharacterData(int sequence, IReadOnlyList<Character> characters)
    {
        if (characters.Count > CharacterSlotCount)
            throw new ArgumentOutOfRangeException(nameof(characters));
        var writer = Begin(LoginOpcode.CharacterData, sequence);
        writer.WriteInt32(0);
        writer.WriteByte(CharacterSlotCount);

        for (var slot = 0; slot < CharacterSlotCount; slot++)
        {
            if (slot >= characters.Count)
            {
                writer.WriteUInt16(0);
                continue;
            }
            var primary = BuildPrimaryRecord(characters[slot]);
            writer.WriteUInt16(checked((ushort)primary.Length));
            writer.WriteBytes(primary);
        }

        for (var slot = 0; slot < CharacterSlotCount; slot++)
        {
            if (slot >= characters.Count)
            {
                writer.WriteInt32(-1);
                continue;
            }
            writer.WriteInt32(0);
            var extension = BuildExtensionRecord(characters[slot]);
            writer.WriteUInt16(checked((ushort)extension.Length));
            writer.WriteBytes(extension);
            writer.WriteBytes(new byte[CharacterStatusExtensionTrailerLength]);
        }
        return writer.ToArray();
    }

    public static byte[] BuildResult(LoginOpcode opcode, int sequence, int result)
    {
        var writer = Begin(opcode, sequence);
        writer.WriteInt32(result);
        return writer.ToArray();
    }

    public static byte[] BuildCreationResult(int sequence, int result, int characterId)
    {
        var writer = Begin(LoginOpcode.CharacterCreation, sequence);
        writer.WriteInt32(result);
        if (result >= 0)
        {
            writer.WriteInt32(characterId);
            if (CreationKey.ByCharacterId) writer.WriteInt32(characterId); else
            writer.WriteInt32(0);
        }
        return writer.ToArray();
    }

    public static byte[] BuildNameCheckResult(int sequence, int result)
    {
        var writer = Begin(LoginOpcode.CharacterNameCheck, sequence);
        writer.WriteInt32(result);
        if (result >= 0)
        {
            writer.WriteInt16(1);
            writer.WriteInt32(0);
        }
        return writer.ToArray();
    }

    /// <summary>
    /// 03:04 with the origins a name is taken on (testing.sameName retail): [0][u16 N][N x u32], each 1..59 once, ascending; with none the
    /// bytes of <see cref="BuildNameCheckResult"/>.
    /// </summary>
    public static byte[] BuildNameCheckOrigins(int sequence, IReadOnlyList<int> taken)
    {
        ArgumentNullException.ThrowIfNull(taken);
        if (taken.Count == 0)
            return BuildNameCheckResult(sequence, 0);
        var writer = Begin(LoginOpcode.CharacterNameCheck, sequence);
        writer.WriteInt32(0);
        writer.WriteUInt16(checked((ushort)taken.Count));
        var last = 0;
        foreach (var origin in taken)
        {
            if (origin <= last || origin > 59)
                throw new ArgumentOutOfRangeException(nameof(taken), "the taken origins are 1..59, each once and ascending");
            writer.WriteInt32(last = origin);
        }
        return writer.ToArray();
    }

    public static byte[] BuildCharacterSelectionResult(
        LoginOpcode opcode,
        int sequence,
        int result,
        ReadOnlySpan<byte> token)
    {
        var writer = Begin(opcode, sequence);
        writer.WriteInt32(result);
        if (result >= 0)
        {
            writer.WriteUInt16(checked((ushort)token.Length));
            writer.WriteBytes(token);
        }
        return writer.ToArray();
    }

    public static byte[] BuildClockSync(int sequence, int timestamp)
    {
        var writer = Begin(LoginOpcode.ClockSync, sequence);
        writer.WriteInt32(timestamp);
        return writer.ToArray();
    }

    private byte[] BuildSlotDescriptors(
        IReadOnlyList<Character> characters,
        bool eulaAccepted,
        ISet<int> advertisedSlotIds)
    {
        advertisedSlotIds.Clear();
        var writer = new NetworkPacketWriter();
        writer.WriteInt32(4);
        writer.WriteInt32(5);
        writer.WriteNullTerminatedUtf8("Test");
        writer.WriteByte(eulaAccepted ? (byte)1 : (byte)0);
        writer.WriteByte(0);
        writer.WriteNullTerminatedUtf8("Test2");

        for (var slot = 0; slot < CharacterSlotCount; slot++)
        {
            var id = slot < characters.Count ? characters[slot].Id : EmptySlotIdBase + slot;
            if (id <= 0 || (slot < characters.Count && id >= EmptySlotIdBase))
                throw new InvalidDataException($"Character ID {id} cannot be advertised safely.");
            if (CharacterSlots.Hides(slot, characters.Count)) id = CharacterSlots.HiddenSlotId; else
            advertisedSlotIds.Add(id);
            writer.WriteInt32(id);
            writer.WriteNullTerminatedUtf8("Test4");
            writer.WriteBytes(LoginCharacterFlags.DescriptorTail());
        }

        var data = writer.ToArray();
        if (data.Length != CharacterSlotDescriptorDataLength)
            throw new InvalidOperationException($"Unexpected chooser descriptor length {data.Length}.");
        return data;
    }

    private static byte[] BuildPrimaryRecord(Character character)
    {
        StoredCharacters.Note(character);
        var writer = new NetworkPacketWriter();
        writer.WriteInt32(character.Id);
        writer.WriteInt32(character.Id);
        writer.WriteFixedUtf8(CharacterNames.Wire(character.Name), CharacterNameFieldLength);
        writer.WriteByte(1);
        writer.WriteInt16(Game.SafeLook.Origin(character.Origin));
        writer.WriteInt16(1);
        writer.WriteByte(character.ServerId == 0 ? (byte)1 : character.ServerId);
        writer.WriteByte(0);
        writer.WriteByte(0);
        writer.WriteInt32(0);
        writer.WriteInt32(character.SavedAt);
        var data = writer.ToArray();
        if (data.Length != CharacterPrimaryRecordLength)
            throw new InvalidOperationException($"Unexpected primary character record length {data.Length}.");
        return data;
    }

    private byte[] BuildExtensionRecord(Character character)
    {
        var record = new byte[CharacterExtensionRecordLength];
        record[0] = _presentation.ScenarioId;
        record[1] = _presentation.WorldId;
        record[2] = 1;

        WriteEquipmentPreview(record, 12, character.HeadEquipmentId);
        WriteEquipmentPreview(record, 31, character.TorsoEquipmentId);
        WriteEquipmentPreview(record, 50, character.ArmsEquipmentId);
        WriteEquipmentPreview(record, 69, character.LegsEquipmentId);
        WriteEquipmentPreview(record, 88, character.CapeEquipmentId);
        WriteEquipmentPreview(record, 107, character.WeaponId);

        record[157] = 1;
        record[158] = 1;

        const int appearance = 162;
        character = Game.SafeLook.Of(character);
        record[appearance] = character.Gender;
        record[appearance + 1] = character.BodyType;
        BinaryPrimitives.WriteInt16BigEndian(record.AsSpan(appearance + 2), character.Face);
        BinaryPrimitives.WriteInt16BigEndian(record.AsSpan(appearance + 4), character.Hairstyle);
        record[appearance + 6] = character.Personality;
        BinaryPrimitives.WriteInt16BigEndian(record.AsSpan(appearance + 7), character.SkinColor);
        BinaryPrimitives.WriteInt16BigEndian(record.AsSpan(appearance + 9), character.HairColor);
        BinaryPrimitives.WriteInt16BigEndian(record.AsSpan(appearance + 11), character.EyeColor);
        return record;
    }

    private static void WriteEquipmentPreview(
        Span<byte> extension,
        int recordOffset,
        ushort catalogId)
    {
        BinaryPrimitives.WriteUInt16BigEndian(
            extension.Slice(recordOffset + 12, sizeof(ushort)),
            catalogId);
        extension[recordOffset + 14] = 0;
    }

    private byte[] BuildServerListData()
    {
        var writer = new NetworkPacketWriter();
        writer.WriteInt16(1);
        writer.WriteInt16(0);
        writer.WriteInt16(0);
        writer.WriteInt16(0);
        writer.WriteByte(_presentation.ScenarioId);
        writer.WriteByte(_presentation.WorldId);
        writer.WriteBytes(new byte[8 + 125 + 50 + 8]);

        for (var index = 0; index < 30; index++)
            writer.WriteBytes(new byte[9]);

        var factions = GetScenarioFactions(_presentation.ScenarioId);
        for (var index = 0; index < 5; index++)
        {
            writer.WriteInt32(1);
            writer.WriteInt32(100);
            writer.WriteByte(index < factions.Length ? factions[index] : (byte)0);
            writer.WriteBytes(new byte[3]);
        }

        for (var row = 0; row < 16; row++)
        {
            writer.WriteInt16((short)row);
            writer.WriteByte((byte)row);
            for (var column = 0; column < 16; column++)
            {
                // Scenario 10: the officer bytes of forces 5, 7 and 9 are their generals, the ruler first.
                if (_presentation.ScenarioId == Legacy.Server.Game.Scenario.ScenarioTen.ScenarioId) writer.WriteByte(Legacy.Server.Game.Scenario.ScenarioTen.OfficerAt(row, column)); else
                writer.WriteByte((byte)((column % 9) + 1));
                writer.WriteInt16((short)(column + 1));
            }
        }

        var address = _presentation.AdvertisedGameAddress.GetAddressBytes();
        var endpointKeys = ServerListKeys.ByForce ? ServerListKeys.For(_presentation.ScenarioId) : null;
        for (var index = 0; index < 5; index++)
        {
            writer.WriteBytes(address);
            writer.WriteUInt16(_presentation.GamePort);
            writer.WriteInt16(0);
            if (endpointKeys is not null) writer.WriteByte(endpointKeys[index]); else
            writer.WriteByte((byte)(index + 1));
            writer.WriteByte(0);
        }
        writer.WriteInt32(1);
        writer.WriteInt16(2);
        writer.WriteByte(3);

        var data = writer.ToArray();
        if (data.Length != ServerListDataLength)
            throw new InvalidOperationException($"Unexpected server-list data length {data.Length}.");
        return data;
    }

    private static byte[] GetScenarioFactions(byte scenarioId) => scenarioId == Legacy.Server.Game.Scenario.ScenarioTen.ScenarioId ? Legacy.Server.Game.Scenario.ScenarioTen.ForceTable() : scenarioId switch
    {
        1 => [10, 12, 5, 6, 9],
        2 => [5, 8, 9],
        3 => [1, 2, 3],
        4 => [5, 12, 11, 7, 9],
        5 => [10, 12, 5, 6, 9],
        6 => [12, 5, 8, 9],
        7 => [10, 12, 5, 6, 9],
        8 => [20, 5, 8, 9],
        9 => [13, 2, 3],
        _ => throw new ArgumentOutOfRangeException(nameof(scenarioId))
    };

    /// <summary>The force table of the 02:03 reply for <paramref name="scenarioId"/> (the five records before the grid).</summary>
    internal static byte[] ScenarioForces(byte scenarioId) => GetScenarioFactions(scenarioId);

    private static NetworkPacketWriter Begin(LoginOpcode opcode, int sequence)
    {
        var writer = new NetworkPacketWriter();
        WriteOpcode(writer, opcode);
        writer.WriteInt32(sequence);
        return writer;
    }
}
