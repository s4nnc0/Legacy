using System.Buffers.Binary;
using System.Text;
using Legacy.Server.Domain;
using Legacy.Server.Game;
using Legacy.Server.Protocol;

namespace Legacy.Server.Battle;

public static class TutorialBattleBootstrapCodec
{
    public const int ParticipantLength = 0x189;
    public const int ConfigurationLength = 0x5C;
    public const int WorldLength = 0x571;
    public const int PacketLength = 1917;
    public const int RuntimePlayerEntityId = 0x100;
    public const int WorldActorSlotCount = 25;
    public const byte FirstBattleMissionMode = 9;
    public const byte FirstBattleStageSelector = 18;
    public const ushort FirstBattleTaskId = FirstBattleWireCodec.TaskId;
    public const int FirstBattleTimeLimitSeconds = 8 * 60;
    public const int SimulationTicksPerSecond = 60;
    public const int FirstBattleTimeLimitTicks =
        FirstBattleTimeLimitSeconds * SimulationTicksPerSecond;

    private const int ParticipantEquipmentCatalogOffset = 244;
    private const int ParticipantEquipmentCatalogLength = 10;
    private const int ParticipantEquipmentColorsOffset = 254;
    private const int ParticipantEquipmentColorsLength = 5;
    private const int AppearanceEquipmentColorsSourceOffset = 12;
    private const int ParticipantActiveFlagOffset = 44;
    private const int DatabaseCharacterIdOffset = 115;
    private const int RuntimeCharacterIdOffset = 119;
    private const int PrimaryNameOffset = 123;
    private const int SecondaryNameOffset = 154;
    private const int NameLength = 31;
    private const int BodyAppearanceOffset = 198;
    private const int BodyAppearanceLength = 14;
    private const int AppearanceBodySourceOffset = 17;
    private const int WeaponCatalogIdOffset = 271;
    internal const int ConfigurationStageVariantOneOffset = 0x0E;
    internal const int ConfigurationStageVariantTwoOffset = 0x0F;
    internal const int ConfigurationMissionModeOffset = 0x10;
    internal const int ConfigurationStageSelectorOffset = 0x11;
    internal const int ConfigurationTaskIdOffset = 0x18;
    internal const int WorldBattleTimeLimitOffset = 0x00;
    private const int WorldActorRecordsOffset = 0x10;
    private const int WorldActorRecordLength = 13;
    internal const int WorldNpcOverridesOffset = 0x1D7;
    internal const int WorldNpcOverrideCount = 52;
    internal const int WorldNpcOverrideLength = 14;
    internal const int WorldModelNameOverridesOffset = 0x4AF;
    internal const int WorldModelNameOverrideCount = 32;

    public static byte[] Build(
        int requestId,
        Character character,
        ClientWeaponDefinition weapon)
    {
        ArgumentNullException.ThrowIfNull(character);
        ArgumentNullException.ThrowIfNull(weapon);
        if (character.Id <= 0 || character.WeaponId != weapon.CatalogId)
            throw new InvalidDataException("Battle character and weapon are inconsistent.");

        var writer = new NetworkPacketWriter();
        WriteOpcode(writer, BattleOpcode.Bootstrap);
        writer.WriteInt32(requestId);
        writer.WriteInt32(1);
        writer.WriteByte(0);
        writer.WriteBytes(new byte[15]);
        writer.WriteInt32(0);
        writer.WriteByte(0);
        writer.WriteByte(0);
        writer.WriteByte(1);

        var participant = BuildParticipant(character, weapon.CatalogId);
        writer.WriteUInt16(ParticipantLength);
        writer.WriteBytes(participant);

        // The exact Legacy asset table resolves selector 18 to the tutorial fort at LoadData/0009/40018000.bin: six isolated interior
        // blocks and opposed central gates.
        writer.WriteUInt16(ConfigurationLength);
        writer.WriteBytes(BuildConfiguration());

        writer.WriteUInt16(WorldLength);
        // testing.progression retail, scenario 10: the player's own ruler on prototype 10 (TutorialRetailRuler).
        if (Game.Scenario.ScenarioTen.Active) writer.WriteBytes(TutorialRetailRuler.Personalize(BuildWorld(weapon.CatalogId), character.Force)); else
        writer.WriteBytes(BuildWorld(weapon.CatalogId));

        var packet = writer.ToArray();
        if (packet.Length != PacketLength)
            throw new InvalidOperationException("Legacy Battle bootstrap length is inconsistent.");
        return packet;
    }

    private static byte[] BuildParticipant(Character character, ushort weaponCatalogId)
    {
        var payload = new byte[ParticipantLength];
        payload[ParticipantActiveFlagOffset] = 1;
        BinaryPrimitives.WriteInt32BigEndian(
            payload.AsSpan(DatabaseCharacterIdOffset),
            character.Id);
        BinaryPrimitives.WriteInt32BigEndian(
            payload.AsSpan(RuntimeCharacterIdOffset),
            RuntimePlayerEntityId);
        WriteFixedUtf8(payload.AsSpan(PrimaryNameOffset, NameLength), Login.CharacterNames.Wire(character.Name));
        WriteFixedUtf8(payload.AsSpan(SecondaryNameOffset, NameLength), Login.CharacterNames.Wire(character.Name));
        BinaryPrimitives.WriteUInt16BigEndian(
            payload.AsSpan(WeaponCatalogIdOffset),
            weaponCatalogId);

        if (CharacterStatus.On) CharacterStatusRows.WriteBootstrapRecord(payload);
        var appearance = GameWireCodec.BuildAppearancePayload(character);
        appearance.AsSpan(0, ParticipantEquipmentCatalogLength).CopyTo(
            payload.AsSpan(
                ParticipantEquipmentCatalogOffset,
                ParticipantEquipmentCatalogLength));
        appearance.AsSpan(
            AppearanceEquipmentColorsSourceOffset,
            ParticipantEquipmentColorsLength).CopyTo(
                payload.AsSpan(
                    ParticipantEquipmentColorsOffset,
                    ParticipantEquipmentColorsLength));
        // Bytes 24..39 are signed combat modifiers, not another equipment appearance block.
        appearance.AsSpan(AppearanceBodySourceOffset, BodyAppearanceLength).CopyTo(
            payload.AsSpan(BodyAppearanceOffset, BodyAppearanceLength));
        return payload;
    }

    private static byte[] BuildWorld(ushort weaponCatalogId)
    {
        var payload = new byte[WorldLength];
        // The HUD clock uses 60 simulation ticks per second.
        BinaryPrimitives.WriteInt32BigEndian(
            payload.AsSpan(WorldBattleTimeLimitOffset, sizeof(int)),
            FirstBattleTimeLimitTicks);
        for (var index = 0; index < WorldActorSlotCount; index++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(
                payload.AsSpan(
                    WorldActorRecordsOffset + index * WorldActorRecordLength),
                weaponCatalogId);
        }
        WriteAuthoredNpcDefaults(payload);
        WriteTutorialNpcPersonalization(payload);
        return payload;
    }

    private static void WriteTutorialNpcPersonalization(Span<byte> world)
    {
        // The authored 160/172 selectors are personalization placeholders.
        BinaryPrimitives.WriteUInt16BigEndian(world.Slice(
            WorldNpcOverridesOffset + (10 - 2) * WorldNpcOverrideLength + 2), 68);

        // Selector 278 resolves to a dedicated generic officer, model 2277.
        BinaryPrimitives.WriteUInt16BigEndian(world.Slice(
            WorldNpcOverridesOffset + (18 - 2) * WorldNpcOverrideLength + 2), 278);

        var names = world.Slice(WorldModelNameOverridesOffset,
            WorldModelNameOverrideCount * 4);
        names.Fill(0xFF);
        BinaryPrimitives.WriteUInt16BigEndian(names, 2277);
        BinaryPrimitives.WriteUInt16BigEndian(names[2..], 55);
    }

    private static void WriteAuthoredNpcDefaults(Span<byte> world)
    {
        for (var index = 0; index < WorldNpcOverrideCount; index++)
        {
            var record = world.Slice(WorldNpcOverridesOffset + index * WorldNpcOverrideLength,
                WorldNpcOverrideLength);
            record.Clear();
            var prototype = index + 2;
            var officer = prototype < 18;
            var model = officer ? 150 + prototype : 172 + (prototype - 18) % 12;
            BinaryPrimitives.WriteUInt16BigEndian(record, 1);
            BinaryPrimitives.WriteUInt16BigEndian(record[2..], checked((ushort)model));
            BinaryPrimitives.WriteUInt16BigEndian(record[4..], officer ? (ushort)244 : (ushort)222);
            // Words +6/+8 are zero in the authored defaults, not player IDs.
            record[10] = 5;
            record[11] = officer ? (byte)2 : (byte)3;
            record[12] = 2;
            // Byte +13 stays false as the protocol default; the client applies it to prototype +19 bit0 while preserving the other flag
            // bits.
        }
    }

    private static byte[] BuildConfiguration()
    {
        var payload = new byte[ConfigurationLength];
        payload[0] = GameWireCodec.PlayerForce;
        payload[ConfigurationStageVariantOneOffset] = 0;
        payload[ConfigurationStageVariantTwoOffset] = 0;
        payload[ConfigurationMissionModeOffset] = FirstBattleMissionMode;
        payload[ConfigurationStageSelectorOffset] = FirstBattleStageSelector;
        BinaryPrimitives.WriteUInt16BigEndian(
            payload.AsSpan(ConfigurationTaskIdOffset),
            FirstBattleTaskId);
        return payload;
    }

    private static void WriteFixedUtf8(Span<byte> destination, string value)
    {
        destination.Clear();
        var maximumLength = destination.Length - 1;
        var offset = 0;
        Span<byte> encoded = stackalloc byte[4];
        foreach (var rune in value.EnumerateRunes())
        {
            var length = rune.EncodeToUtf8(encoded);
            if (offset + length > maximumLength)
                break;
            encoded[..length].CopyTo(destination[offset..]);
            offset += length;
        }
    }

    private static void WriteOpcode(NetworkPacketWriter writer, BattleOpcode opcode)
        => writer.WriteUInt16((ushort)opcode);
}
