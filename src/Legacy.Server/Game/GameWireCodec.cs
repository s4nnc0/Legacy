using System.Buffers.Binary;
using System.Text;
using Legacy.Server.Domain;
using Legacy.Server.Protocol;
using Legacy.Server.World;

namespace Legacy.Server.Game;

public static class GameWireCodec
{
    public const int PlayerEntityId = 0x100;
    public const byte PlayerForce = 2;
    private const int HouseHeaderLength = 10;
    private const int HouseEntryLength = 21;
    private const int HouseEntryCount = 255;
    private const int EntityIdentityLength = 76;
    private const int EntityAppearanceLength = 31;

    public static void WriteOpcode(NetworkPacketWriter writer, GameOpcode opcode)
        => writer.WriteUInt16((ushort)opcode);

    public static byte[] BuildLogin(int sequence, bool accepted)
        => BuildResult(GameOpcode.Login, sequence, accepted ? 0 : -1);

    public static byte[] BuildHeartbeat(int value)
    {
        var writer = new NetworkPacketWriter();
        WriteOpcode(writer, GameOpcode.Heartbeat);
        writer.WriteInt32(value);
        return writer.ToArray();
    }

    public static byte[] BuildSceneControlReady()
    {
        var writer = new NetworkPacketWriter();
        WriteOpcode(writer, GameOpcode.SceneControlReady);
        writer.WriteInt32(0);
        writer.WriteInt32(0);
        return writer.ToArray();
    }

    public static byte[] BuildRoomState(int requestId, DateTime localTime, TownWeather.Snapshot? atmosphere = null)
    {
        var writer = Begin(GameOpcode.RoomState, requestId);
        writer.WriteInt32(0);
        if (atmosphere is { } time) writer.WriteInt32(time.PackedTime); else
        writer.WriteInt32(localTime.Hour * 60 + localTime.Minute);
        writer.WriteBytes(new byte[12]);
        writer.WriteByte(1);
        writer.WriteByte(PlayerForce);
        writer.WriteByte(0);
        if (atmosphere is not null) writer.WriteUInt16(TownWeather.ClockRate); else
        writer.WriteUInt16(4);
        writer.WriteByte(0);
        if (atmosphere is { } now) writer.WriteByte(now.Weather); else
        writer.WriteByte(1);
        if (atmosphere is { } before) writer.WriteByte(before.Weather); else
        writer.WriteByte(0);
        writer.WriteByte(0);
        writer.WriteInt32(PlayerEntityId);
        writer.WriteInt32(0);
        writer.WriteByte(0);
        writer.WriteByte(0xFF);
        writer.WriteByte(0);
        writer.WriteInt32(1);
        writer.WriteByte(1);
        writer.WriteByte(0);
        writer.WriteByte(0);
        for (var table = 0; table < 2; table++)
            for (var entry = 0; entry < 5; entry++)
                writer.WriteUInt16(0);
        for (var table = 0; table < 2; table++)
        {
            for (var entry = 0; entry < 8; entry++)
            {
                writer.WriteByte(0);
                writer.WriteUInt16(0);
            }
        }
        writer.WriteBytes(new byte[10]);
        var policy = new byte[9];
        policy[3] = 1;
        writer.WriteBytes(policy);
        var packet = writer.ToArray();
        if (packet.Length != 140)
            throw new InvalidOperationException($"Unexpected room-state length {packet.Length}.");
        return packet;
    }

    public static byte[] BuildSceneTransition(
        Scene scene,
        IReadOnlyList<HouseFurnitureItem>? houseFurniture = null)
    {
        ArgumentNullException.ThrowIfNull(scene);
        var writer = new NetworkPacketWriter();
        WriteOpcode(writer, GameOpcode.SceneTransition);
        writer.WriteInt32(scene.Key);
        writer.WriteInt32(0);
        switch (scene.Kind)
        {
            case SceneKind.Generic:
            case SceneKind.Type3:
            case SceneKind.QuestRoom:
            case SceneKind.NativeBattleResults:
            case SceneKind.NativeBattleRoom:
            case SceneKind.BattlePreparation:
                break;
            case SceneKind.House:
            {
                var data = BuildHouseSceneData(scene, houseFurniture);
                writer.WriteInt16(checked((short)data.Length));
                writer.WriteBytes(data);
                break;
            }
            case SceneKind.Type4:
                writer.WriteInt16(33);
                writer.WriteBytes(new byte[33]);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(scene));
        }
        return writer.ToArray();
    }

    public static byte[] BuildHouseFurnitureBootstrap(
        int sequence,
        Scene scene,
        IReadOnlyList<HouseFurnitureItem> houseFurniture)
    {
        if (scene.Kind != SceneKind.House)
            throw new ArgumentException("Furniture bootstrap requires a House scene.", nameof(scene));
        var data = BuildHouseSceneData(scene, houseFurniture);
        var writer = Begin(GameOpcode.HouseFurnitureBootstrap, sequence);
        writer.WriteInt32(0);
        writer.WriteInt32(scene.Key);
        writer.WriteUInt16(checked((ushort)data.Length));
        writer.WriteBytes(data);
        return writer.ToArray();
    }

    public static byte[] BuildGameSync(int sequence, Scene scene, LieutenantHouse? lieutenants = null)
    {
        lieutenants ??= new LieutenantHouse();
        var writer = Begin(GameOpcode.GameSync, sequence);
        writer.WriteInt32(0);
        var probeTargets = lieutenants.InteractionTargets(scene.Key);
        var needsExtension = scene.Kind == SceneKind.Generic
            || scene.InteractionTargets.Count > 0
            || probeTargets.Count > 0;
        if (!needsExtension)
            return writer.ToArray();
        writer.WriteInt32(scene.Key);
        writer.WriteUInt16(0);
        writer.WriteUInt16(0);
        writer.WriteByte(0);
        var targets = CityCommunal.On ? CityCommunal.TargetsFor(scene, probeTargets) : scene.InteractionTargets;
        writer.WriteByte(checked((byte)(targets.Count + probeTargets.Count)));
        foreach (var target in targets)
            writer.WriteInt32(target);
        foreach (var target in probeTargets)
            writer.WriteInt32(target);
        writer.WriteByte(0);
        return writer.ToArray();
    }

    public static byte[] BuildStaticNpcScripts(IReadOnlyList<int> selectors)
    {
        if (selectors.Count is < 1 or > 16 || selectors.Distinct().Count() != selectors.Count)
            throw new ArgumentOutOfRangeException(nameof(selectors));
        var writer = new NetworkPacketWriter();
        WriteOpcode(writer, GameOpcode.RunStaticNpcScripts);
        foreach (var selector in selectors)
        {
            if (selector <= 0)
                throw new ArgumentOutOfRangeException(nameof(selectors));
            writer.WriteInt32(selector);
            writer.WriteUInt16(0);
        }
        return writer.ToArray();
    }

    public static byte[] BuildClientScriptStart(int selector)
    {
        if (selector <= 0)
            throw new ArgumentOutOfRangeException(nameof(selector));
        var writer = new NetworkPacketWriter();
        WriteOpcode(writer, GameOpcode.StartClientScript);
        writer.WriteInt32(selector);
        writer.WriteUInt16(0);
        return writer.ToArray();
    }

    public static byte[] BuildSceneData(
        int sequence,
        int sceneKey,
        Scene scene,
        IReadOnlyList<HouseFurnitureItem>? houseFurniture = null)
    {
        var writer = Begin(GameOpcode.SceneData, sequence);
        writer.WriteInt32(0);
        writer.WriteInt32(sceneKey);
        writer.WriteBytes(scene.SceneDataHeader.Length == HouseHeaderLength
            ? BuildHouseSceneData(scene, houseFurniture)
            : BuildEmptyHouseSceneData());
        writer.WriteByte(0);
        return writer.ToArray();
    }

    public static byte[] BuildEntityInfo(int sequence, int entityId, Character character, LieutenantHouse? lieutenants = null)
    {
        lieutenants ??= new LieutenantHouse();
        var name = Encoding.UTF8.GetBytes(lieutenants.Owns(entityId)
            ? lieutenants.NameFor(entityId)
            : OriginSuffix.Active ? OriginSuffix.Qualified(character)
            : $"{Login.CharacterNames.Wire(character.Name)}.DH{Math.Max(1, (int)character.ServerId)}");
        var writer = Begin(GameOpcode.EntityInfo, sequence);
        writer.WriteInt32(0);
        writer.WriteInt32(entityId);
        var identity = new byte[EntityIdentityLength];
        identity[0] = PlayerForce;
        if (lieutenants.Owns(entityId))
        {
            identity[0x1f] = 0xFF;
            identity[0x1a] = LieutenantHouse.Variant();
            var kind = LieutenantHouse.Kind();
            identity[0x14] = (byte)(kind >> 8);
            identity[0x15] = (byte)kind;
            identity[0x20] = LieutenantHouse.CharFlag2();
        }
        var nameLength = Math.Min(name.Length, 30);
        name.AsSpan(0, nameLength).CopyTo(identity.AsSpan(3));
        if (lieutenants.Owns(entityId))
        {
            var end = 3 + nameLength + 1;
            if (end + 5 <= identity.Length)
            {
                identity[end] = lieutenants.CharFlagFor(entityId);
                identity[end + 1] = LieutenantHouse.CharFlag2();
                var characterId = lieutenants.CharacterIdFor(entityId);
                identity[end + 2] = (byte)(characterId >> 8); // u16 BE - the catalogue id
                identity[end + 3] = (byte)characterId;
                identity[end + 4] = LieutenantHouse.Variant();
            }
        }
        lieutenants.ApplyPoke('i', entityId, identity);
        writer.WriteBytes(identity);
        return writer.ToArray();
    }

    public static byte[] BuildEntityInfoFailure(int sequence, int entityId)
    {
        var writer = Begin(GameOpcode.EntityInfo, sequence);
        writer.WriteInt32(-1);
        writer.WriteInt32(entityId);
        return writer.ToArray();
    }

    public static byte[] BuildEntityPosition(
        int sequence,
        int entityId,
        SceneSpawn spawn,
        int result = 0,
        LieutenantHouse? lieutenants = null,
        bool applyCompanionOffset = true)
    {
        lieutenants ??= new LieutenantHouse();
        var writer = Begin(GameOpcode.EntityPosition, sequence);
        writer.WriteInt32(result);
        writer.WriteInt32(entityId);
        var offset = applyCompanionOffset ? lieutenants.XOffsetFor(entityId) : 0;
        writer.WriteInt16((short)Math.Clamp((int)spawn.X + offset, short.MinValue, short.MaxValue));
        writer.WriteInt16(spawn.Z);
        writer.WriteByte(spawn.Height);
        writer.WriteByte(spawn.Heading);
        if (lieutenants.Owns(entityId))
        {
            writer.WriteByte(lieutenants.ActionFor(entityId));
            writer.WriteByte(LieutenantHouse.Action2());
        }
        else
        {
            writer.WriteByte(0);
            writer.WriteByte(0);
        }
        return writer.ToArray();
    }

    public static byte[] BuildEntityAppearance(
        GameOpcode opcode,
        int sequence,
        int entityId,
        Character character,
        LieutenantHouse? lieutenants = null)
    {
        lieutenants ??= new LieutenantHouse();
        if (opcode is not (GameOpcode.EntityAppearanceVariant11 or GameOpcode.EntityAppearance))
            throw new ArgumentOutOfRangeException(nameof(opcode));
        var writer = Begin(opcode, sequence);
        writer.WriteInt32(0);
        writer.WriteInt32(entityId);
        var appearance = lieutenants.Owns(entityId)
            ? lieutenants.BuildSafeAppearance(entityId)
            : BuildAppearance(character);
        writer.WriteUInt16(checked((ushort)appearance.Length));
        writer.WriteBytes(appearance);
        return writer.ToArray();
    }

    public static byte[] BuildEntityAppearanceFailure(
        GameOpcode opcode,
        int sequence,
        int entityId)
    {
        var writer = Begin(opcode, sequence);
        writer.WriteInt32(-1);
        writer.WriteInt32(entityId);
        writer.WriteUInt16(0);
        return writer.ToArray();
    }

    public static byte[] BuildFriends(int sequence)
    {
        var writer = Begin(GameOpcode.Friends, sequence);
        writer.WriteInt32(0);
        writer.WriteUInt16(12);
        writer.WriteUInt16(0);
        writer.WriteUInt16(0);
        return writer.ToArray();
    }

    public static byte[] BuildNotices(int sequence)
    {
        var writer = Begin(GameOpcode.Notices, sequence);
        writer.WriteInt32(1);
        writer.WriteUInt16(0);
        writer.WriteUInt16(150);
        writer.WriteBytes(new byte[150]);
        return writer.ToArray();
    }

    /// <summary>Takes bodies out of the scene.</summary>
    public static byte[] BuildEntityRemoval(params int[] entityIds)
    {
        ArgumentNullException.ThrowIfNull(entityIds);
        if (entityIds.Length is 0 or > 0x40)
            throw new ArgumentOutOfRangeException(nameof(entityIds));
        var writer = new NetworkPacketWriter();
        WriteOpcode(writer, GameOpcode.EntityRemoval);
        writer.WriteUInt16((ushort)entityIds.Length);
        foreach (var id in entityIds)
            writer.WriteInt32(id);
        return writer.ToArray();
    }

    public static byte[] BuildSceneTaskPanelData(
        int sequence,
        ushort taskId,
        ReadOnlySpan<byte> payload)
    {
        var writer = Begin(GameOpcode.SceneTaskAction, sequence);
        writer.WriteInt32(0);
        writer.WriteUInt16(taskId);
        writer.WriteBytes(payload);
        return writer.ToArray();
    }

    public const ushort TaskOptionResultOpcode = 0x031C;

    /// <summary>S2C 03 1C: u32 sequence, i32 result, u16 task, big endian (12 bytes).</summary>
    public static byte[] BuildTaskOptionResult(int sequence, int result, ushort taskId)
    {
        var writer = Begin((GameOpcode)TaskOptionResultOpcode, sequence);
        writer.WriteInt32(result);
        writer.WriteUInt16(taskId);
        return writer.ToArray();
    }

    public static byte[] BuildNpcInteractionCompletion(
        int requestId,
        int entityId,
        short clientTask = -1)
    {
        if (clientTask is < -1 or > 489)
            throw new ArgumentOutOfRangeException(nameof(clientTask));
        var writer = Begin(GameOpcode.NpcInteractionCompletion, requestId);
        writer.WriteInt32(0);
        writer.WriteInt32(entityId);
        writer.WriteInt16(clientTask);
        return writer.ToArray();
    }

    /// <summary>Answers the panel request behind the Status window and both dismissal prompts.</summary>
    public static byte[] BuildLieutenantStatus(
        int sequence,
        ushort taskId,
        string lieutenantName,
        string ownerName,
        byte marker = 0)
    {
        var writer = Begin(GameOpcode.SceneTaskData, sequence);
        writer.WriteInt32(0);
        writer.WriteUInt16(taskId);
        var body = BuildLieutenantRecord(lieutenantName);
        body[0] = marker;
        writer.WriteBytes(body);
        var owner = Encoding.UTF8.GetBytes(Login.CharacterNames.Wire(ownerName ?? string.Empty));
        writer.WriteBytes(owner.AsSpan(0, Math.Min(owner.Length, 30)).ToArray());
        writer.WriteByte(0);
        writer.WriteUInt16(0);
        return writer.ToArray();
    }

    private static byte[] BuildLieutenantRecord(string name)
    {
        var record = new byte[79];
        var text = Encoding.UTF8.GetBytes(name);
        Array.Copy(text, 0, record, 1, Math.Min(text.Length, 30));
        record[1 + 31] = LieutenantHouse.SpeciesKindForName(name);
        record[1 + 33] = LieutenantHouse.SlotForName(name);
        record[1 + 49] = 20;
        return record;
    }

    public static byte[] BuildMount(
        int riderEntityId,
        int mountEntityId,
        ushort fieldA,
        SceneSpawn at,
        byte mode)
    {
        var writer = Begin(GameOpcode.Mount, riderEntityId);
        writer.WriteInt32(mountEntityId);
        writer.WriteUInt16(fieldA);
        writer.WriteInt16(at.X);
        writer.WriteInt16(at.Z);
        writer.WriteByte(at.Height);
        writer.WriteByte(at.Heading);
        writer.WriteByte(mode);
        return writer.ToArray();
    }

    public static byte[] BuildSceneInteractionCompletion(
        int requestId,
        int target,
        short clientTask = -1)
    {
        var writer = Begin(GameOpcode.SceneInteraction, requestId);
        writer.WriteInt32(0);
        writer.WriteInt32(target);
        writer.WriteInt16(clientTask);
        return writer.ToArray();
    }

    public static byte[] BuildChatDisplay(int sequence, string message)
    {
        var writer = Begin(GameOpcode.ChatDisplay, sequence);
        writer.WriteInt32(0);
        writer.WriteByte(0);
        writer.WriteNullTerminatedUtf8(TruncateUtf8(message, 540));
        return writer.ToArray();
    }

    public static byte[] BuildResult(GameOpcode opcode, int sequence, int result)
    {
        var writer = Begin(opcode, sequence);
        writer.WriteInt32(result);
        return writer.ToArray();
    }

    private static byte[] BuildHouseSceneData(
        Scene scene,
        IReadOnlyList<HouseFurnitureItem>? houseFurniture)
    {
        // testing.progression retail: the new House's remodel in header bytes +1..+3 (Scenario.RetailHouse.WithRemodel).
        if (Legacy.Server.Configuration.ProgressionRules.Retail) scene = Legacy.Server.Game.Scenario.RetailHouse.WithRemodel(scene);
        if (scene.SceneDataHeader.Length != HouseHeaderLength)
            throw new InvalidDataException($"Scene '{scene.Id}' has no 10-byte House header.");
        var data = BuildEmptyHouseSceneData();
        scene.SceneDataHeader.CopyTo(data, 0);
        if (houseFurniture is null)
        {
            foreach (var item in scene.Objects)
            {
                var offset = HouseHeaderLength + item.Slot * HouseEntryLength;
                data[offset + 12] = item.Orientation;
                BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(offset + 13), item.TemplateId);
                BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(offset + 15), item.X);
                BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(offset + 17), item.Y);
                BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(offset + 19), item.Z);
            }
            return data;
        }

        var occupiedSlots = new HashSet<byte>();
        foreach (var item in houseFurniture)
        {
            item.Validate();
            if (!occupiedSlots.Add(item.Slot))
                throw new InvalidDataException($"Furniture slot {item.Slot} is duplicated.");
            var offset = HouseHeaderLength + item.Slot * HouseEntryLength;
            item.WirePrefix.CopyTo(data, offset);
            data[offset + 12] = item.Orientation;
            BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(offset + 13), item.TemplateId);
            BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(offset + 15), item.X);
            BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(offset + 17), item.Y);
            BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(offset + 19), item.Z);
        }
        return data;
    }

    private static byte[] BuildEmptyHouseSceneData()
    {
        var data = new byte[HouseHeaderLength + HouseEntryCount * HouseEntryLength];
        for (var slot = 0; slot < HouseEntryCount; slot++)
            data[HouseHeaderLength + slot * HouseEntryLength + 12] = 0xFF;
        return data;
    }

    private static byte[] BuildAppearance(Character character)
    {
        var data = new byte[EntityAppearanceLength];
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(0), character.TorsoEquipmentId);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(2), character.HeadEquipmentId);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(4), character.ArmsEquipmentId);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(6), character.LegsEquipmentId);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(8), character.CapeEquipmentId);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(10), character.WeaponId);
        // Bytes 12..16 are the five equipment color selectors.
        if (GearColours.Active) GearColours.Write(data.AsSpan(12, 5), character);
        character = SafeLook.Of(character);
        data[17] = character.Gender;
        data[18] = character.BodyType;
        BinaryPrimitives.WriteInt16BigEndian(data.AsSpan(19), character.Face);
        BinaryPrimitives.WriteInt16BigEndian(data.AsSpan(21), character.Hairstyle);
        data[23] = character.Personality;
        BinaryPrimitives.WriteInt16BigEndian(data.AsSpan(24), character.SkinColor);
        BinaryPrimitives.WriteInt16BigEndian(data.AsSpan(26), character.HairColor);
        BinaryPrimitives.WriteInt16BigEndian(data.AsSpan(28), character.EyeColor);
        return data;
    }

    public static byte[] BuildAppearancePayload(Character character)
    {
        ArgumentNullException.ThrowIfNull(character);
        return BuildAppearance(character);
    }

    private static string TruncateUtf8(string value, int maximumBytes)
    {
        var builder = new StringBuilder();
        var byteCount = 0;
        foreach (var rune in value.EnumerateRunes())
        {
            if (byteCount + rune.Utf8SequenceLength > maximumBytes)
                break;
            builder.Append(rune.ToString());
            byteCount += rune.Utf8SequenceLength;
        }
        return builder.ToString();
    }

    private static NetworkPacketWriter Begin(GameOpcode opcode, int sequence)
    {
        var writer = new NetworkPacketWriter();
        WriteOpcode(writer, opcode);
        writer.WriteInt32(sequence);
        return writer;
    }
}
