using System.Buffers.Binary;
using Legacy.Server.Domain;
using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

/// <summary>The battle room of a Campaign front: application 9 (scene type 0x1A) in mode 5.</summary>
public static class CampaignRoomWireCodec
{
    public const ushort CreateRequest = 0x0803;
    public const ushort JoinRequest = 0x0805;
    public const byte CampaignMode = 5;

    public const int RequestConfigurationLength = 207;
    public const int ConfigurationLength = 183;
    public const int PlayerRowLength = 198;
    public const int CompanionRowLength = 123;
    public const int TeamHeaderLength = 56;
    public const int HeaderLength = 4 + 2 * TeamHeaderLength;
    public const int ConfigurationOffset = HeaderLength + 8 * PlayerRowLength + 8 * CompanionRowLength;
    public const int DescriptorLength = ConfigurationOffset + ConfigurationLength;
    public const int LoadoutLength = 54 + 4 * PlayerRowLength + 4 * CompanionRowLength;
    public const int TeamCapacity = 4;
    public const int WaitingTimer = 181;

    internal const int ModeOffset = 6;
    internal const int OwnForceOffset = 7;
    internal const int EnemyForceOffset = 8;
    internal const int TimerOffset = 26;
    internal const int TaskOffset = 50;
    internal const int CapacityOffset = 58;
    internal const int BattlefieldOffset = 62;
    internal const int CampaignOffset = 64;
    internal const int FrontOffset = 68;
    internal const int MapOffset = 56;
    internal const int ForceListOffset = 99;
    internal const int VictoryConditionOffset = 112;
    private const int SharedPrefixLength = 167; // Wire 0..166 are identical in request and response
    private const int RequestTailOffset = 192;

    /// <summary>The fields of a 0803 configuration the council filled in.</summary>
    public readonly record struct Request(byte Mode, byte OwnForce, byte EnemyForce, byte Battlefield, uint Campaign, byte Front);

    public static bool TryReadRequest(ReadOnlySpan<byte> configuration, out Request request)
    {
        request = default;
        if (configuration.Length != RequestConfigurationLength)
            return false;
        request = new Request(configuration[ModeOffset], configuration[OwnForceOffset], configuration[EnemyForceOffset],
            configuration[BattlefieldOffset], BinaryPrimitives.ReadUInt32BigEndian(configuration[CampaignOffset..]),
            configuration[FrontOffset]);
        return true;
    }

    /// <summary>
    /// The response configuration of the room: the client's own 0803 configuration in the 183-byte layout, with the fields the server
    /// decides.
    /// </summary>
    public static byte[] BuildConfiguration(ReadOnlySpan<byte> request, CampaignEvent campaign, int side, byte front,
        byte map = 0, byte variant = 0)
    {
        ArgumentNullException.ThrowIfNull(campaign);
        if (request.Length != RequestConfigurationLength || side is not (0 or 1) || front >= CampaignCouncil.FrontCount)
            throw new ArgumentOutOfRangeException(nameof(request));
        var configuration = new byte[ConfigurationLength];
        request[..SharedPrefixLength].CopyTo(configuration);
        configuration[SharedPrefixLength] = request[SharedPrefixLength];
        request[RequestTailOffset..].CopyTo(configuration.AsSpan(SharedPrefixLength + 1));
        var own = side == 0 ? campaign.FirstForce : campaign.SecondForce;
        var enemy = side == 0 ? campaign.SecondForce : campaign.FirstForce;
        configuration[ModeOffset] = CampaignMode;
        configuration[OwnForceOffset] = own;
        configuration[EnemyForceOffset] = enemy;
        BinaryPrimitives.WriteInt32BigEndian(configuration.AsSpan(TimerOffset), WaitingTimer);
        BinaryPrimitives.WriteUInt16BigEndian(configuration.AsSpan(TaskOffset), 0);
        configuration[CapacityOffset] = TeamCapacity;
        configuration[CapacityOffset + 1] = TeamCapacity;
        configuration[BattlefieldOffset] = campaign.Battlefield;
        BinaryPrimitives.WriteUInt32BigEndian(configuration.AsSpan(CampaignOffset), campaign.Id);
        configuration[FrontOffset] = front;
        configuration[MapOffset] = map;
        configuration[VictoryConditionOffset] = variant;
        for (var i = 0; i < 4; i++)
        {
            configuration[ForceListOffset + i * 2] = i == 0 ? own : (byte)0;
            configuration[ForceListOffset + i * 2 + 1] = i == 0 ? enemy : (byte)0;
        }
        return configuration;
    }

    public static byte[] BuildCreate(int sequence, int handle)
    {
        var writer = Begin(CreateRequest, sequence, 0);
        writer.WriteInt32(handle);
        return writer.ToArray();
    }

    public static byte[] BuildJoin(int sequence) => Begin(JoinRequest, sequence, 1).ToArray();

    /// <summary>080B of a room with the local player alone in team 0 slot 0.</summary>
    public static byte[] BuildDescriptor(int sequence, int handle, Character character, ReadOnlySpan<byte> configuration)
    {
        if (configuration.Length != ConfigurationLength)
            throw new ArgumentOutOfRangeException(nameof(configuration));
        var blob = new byte[DescriptorLength];
        BinaryPrimitives.WriteInt32BigEndian(blob, handle);
        blob[4] = 1; // Team 0 participants -> room +6
        BuildPlayer(character).CopyTo(blob, HeaderLength);
        configuration.CopyTo(blob.AsSpan(ConfigurationOffset));
        var writer = Begin((ushort)GameOpcode.QuestRoomDescriptor, sequence, 0);
        writer.WriteInt32(handle);
        writer.WriteUInt16(DescriptorLength);
        writer.WriteBytes(blob);
        writer.WriteInt32(0);
        writer.WriteInt32(0);
        return writer.ToArray();
    }

    public static byte[] BuildLoadout(int sequence, int handle, Character character)
    {
        var blob = new byte[LoadoutLength];
        BuildPlayer(character).CopyTo(blob, 54);
        var writer = Begin((ushort)GameOpcode.QuestRoomLoadout, sequence, 0);
        writer.WriteInt32(handle);
        writer.WriteUInt16(LoadoutLength);
        writer.WriteBytes(blob);
        return writer.ToArray();
    }

    /// <summary>080A: the local team stays not ready; the waiting timer is kept.</summary>
    public static byte[] BuildNotReady(int sequence, int handle, int status)
    {
        var writer = Begin((ushort)GameOpcode.QuestRoomReady, sequence, status);
        writer.WriteInt32(handle);
        writer.WriteInt32(WaitingTimer);
        writer.WriteByte(0);
        writer.WriteByte(0);
        for (var slot = 0; slot < 4; slot++) writer.WriteInt32(0);
        return writer.ToArray();
    }

    public static byte[] BuildAcknowledgement(GameOpcode opcode, int sequence, int status = 0) =>
        Begin((ushort)opcode, sequence, status).ToArray();

    /// <summary>A primary row.</summary>
    private static byte[] BuildPlayer(Character character)
    {
        ArgumentNullException.ThrowIfNull(character);
        var row = new byte[PlayerRowLength];
        BinaryPrimitives.WriteInt32BigEndian(row, GameWireCodec.PlayerEntityId);
        BinaryPrimitives.WriteInt16BigEndian(row.AsSpan(10), SafeLook.Origin(character.Origin));
        BinaryPrimitives.WriteUInt16BigEndian(row.AsSpan(55), character.WeaponId);
        WriteName(row.AsSpan(128, 31), Login.CharacterNames.Wire(character.Name));
        if (CharacterStatus.On) CharacterStatusRows.WriteRoomRow(row);
        GameWireCodec.BuildAppearancePayload(character).CopyTo(row, 167);
        return row;
    }

    private static void WriteName(Span<byte> destination, string value)
    {
        var written = 0;
        foreach (var rune in value.EnumerateRunes())
        {
            if (written + rune.Utf8SequenceLength >= destination.Length) break;
            written += rune.EncodeToUtf8(destination[written..]);
        }
    }

    private static NetworkPacketWriter Begin(ushort opcode, int sequence, int result)
    {
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(opcode);
        writer.WriteInt32(sequence);
        writer.WriteInt32(result);
        return writer;
    }
}
