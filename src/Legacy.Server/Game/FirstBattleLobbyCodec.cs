using System.Buffers.Binary;
using System.Text;
using Legacy.Server.Battle;
using Legacy.Server.Domain;
using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

public static class FirstBattleLobbyCodec
{
    public const int PlayerRowLength = 198;
    public const int CompanionRowLength = 123;
    public const int ConfigurationLength = 183;
    public const int ConfigurationOffset = 116 + 8 * PlayerRowLength + 8 * CompanionRowLength;
    public const int DescriptorLength = ConfigurationOffset + ConfigurationLength;
    public const int LoadoutLength = 54 + 4 * PlayerRowLength + 4 * CompanionRowLength;
    public const int InitialTimer = 181; // UI subtracts one before drawing 03:00.
    public const int ReadyTimer = 11;

    public static byte[] BuildDescriptor(int sequence, int handle, Character character)
    {
        var blob = new byte[DescriptorLength];
        WriteInt32(blob, 0, handle);
        blob[4] = 1; // Blue membership count; the red header starts at byte 60.
        BuildPlayer(character).CopyTo(blob, 116);
        // Eight primary rows are interleaved blue/red, then eight companion rows.
        var config = FirstBattleWireCodec.CopyClientConfiguration().AsSpan(0, ConfigurationLength).ToArray();
        config[6] = 9; // Native QUEST mode, NOT configuration[4].
        config[7] = GameWireCodec.PlayerForce;
        config[8] = 0; // Enemy Army; must not match the local force and invert sides.
        WriteInt32(config, 26, InitialTimer);
        config[56] = TutorialBattleBootstrapCodec.FirstBattleStageSelector;
        config[58] = 1; // One permitted blue slot, all other positions closed.
        config[59] = 0;
        config.CopyTo(blob, ConfigurationOffset);
        var writer = Begin(GameOpcode.QuestRoomDescriptor, sequence);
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
        // 08:0F refreshes the local team's four players and four companions.
        BuildPlayer(character).CopyTo(blob, 54);
        var writer = Begin(GameOpcode.QuestRoomLoadout, sequence);
        writer.WriteInt32(handle);
        writer.WriteUInt16(LoadoutLength);
        writer.WriteBytes(blob);
        return writer.ToArray();
    }

    public static byte[] BuildReady(int sequence, int handle, bool ready, int status = 0, int? timer = null)
    {
        var writer = Begin(GameOpcode.QuestRoomReady, sequence, status);
        writer.WriteInt32(handle);
        writer.WriteInt32(timer ?? (ready ? ReadyTimer : InitialTimer));
        writer.WriteByte(ready ? (byte)1 : (byte)0);
        writer.WriteByte(0);
        writer.WriteInt32(ready ? 1 : 0);
        for (var slot = 1; slot < 4; slot++) writer.WriteInt32(0);
        return writer.ToArray();
    }

    public static byte[] BuildAcknowledgement(GameOpcode opcode, int sequence, int status = 0)
        => Begin(opcode, sequence, status).ToArray();

    public static byte[] BuildEndpoint(BattlePresentation presentation)
    {
        var writer = Begin(GameOpcode.QuestBattleEndpoint, 0);
        writer.WriteNullTerminatedUtf8(presentation.Address.ToString());
        writer.WriteUInt16(presentation.Port);
        return writer.ToArray();
    }

    public static byte[] BuildStart() => Begin(GameOpcode.QuestBattleStart, 0).ToArray();

    private static byte[] BuildPlayer(Character character)
    {
        ArgumentNullException.ThrowIfNull(character);
        if (character.Id <= 0) throw new ArgumentOutOfRangeException(nameof(character));
        var row = new byte[PlayerRowLength];
        WriteInt32(row, 0, character.Id);
        BinaryPrimitives.WriteInt16BigEndian(row.AsSpan(10), SafeLook.Origin(character.Origin));
        BinaryPrimitives.WriteUInt16BigEndian(row.AsSpan(55), character.WeaponId);
        // The native formatter adds the localized origin suffix itself.
        WriteUtf8(row.AsSpan(128, 31), Login.CharacterNames.Wire(character.Name));
        if (CharacterStatus.On) CharacterStatusRows.WriteRoomRow(row);
        GameWireCodec.BuildAppearancePayload(character).CopyTo(row, 167);
        return row;
    }

    private static void WriteUtf8(Span<byte> destination, string value)
    {
        var written = 0;
        foreach (var rune in value.EnumerateRunes())
        {
            if (written + rune.Utf8SequenceLength >= destination.Length) break;
            written += rune.EncodeToUtf8(destination[written..]);
        }
    }

    private static void WriteInt32(byte[] data, int offset, int value)
        => BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(offset), value);

    private static NetworkPacketWriter Begin(GameOpcode opcode, int sequence, int status = 0)
    {
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, opcode);
        writer.WriteInt32(sequence);
        writer.WriteInt32(status);
        return writer;
    }
}
