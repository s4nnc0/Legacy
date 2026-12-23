using Legacy.Server.Battle;
using Legacy.Server.Domain;
using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

public sealed record ArmoryRosterEntry(
    WeaponInstance Instance,
    ClientWeaponDefinition Definition);

public readonly record struct ArmoryRoster(
    byte[] Packet,
    IReadOnlyDictionary<byte, int> WeaponInstanceIdsByToken);

public static class ArmoryWireCodec
{
    public const ushort TaskId = 140;
    public const byte InteractionMode = 3;
    public const byte EndMarker = 0x48;
    public const int RecordLength = 44;
    public const int EmptyRosterPacketLength = 29;
    public const int ActionPacketLength = 20;

    public static ArmoryRoster BuildRoster(
        int sequence,
        IReadOnlyList<ArmoryRosterEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (ArmorySlots.Active) { if (entries.Count > ArmorySlots.Capacity) throw new ArgumentException($"The Legacy Armory roster holds at most {ArmorySlots.Capacity} weapons (testing.armorySlots).", nameof(entries)); } else
        if (entries.Count > ClientWeaponCatalog.ArmoryStorageCapacity)
        {
            throw new ArgumentException(
                $"The starter Legacy Armory stores at most " +
                $"{ClientWeaponCatalog.ArmoryStorageCapacity} weapons.",
                nameof(entries));
        }

        var writer = Begin(GameOpcode.SceneTaskData, sequence, 0);
        writer.WriteUInt16(TaskId);
        writer.WriteByte(InteractionMode);
        writer.WriteInt32(entries.Count);
        if (ArmorySlots.Active) writer.WriteInt32(ArmorySlots.Capacity); else
        writer.WriteInt32(ClientWeaponCatalog.ArmoryStorageCapacity);
        writer.WriteBytes(new byte[7]);
        var weaponInstanceIdsByToken = new Dictionary<byte, int>(entries.Count);
        var instanceIds = new HashSet<int>();
        for (var index = 0; index < entries.Count; index++)
        {
            var token = TokenForIndex(index);
            var entry = entries[index]
                ?? throw new ArgumentException("Armory rows cannot be null.", nameof(entries));
            ArgumentNullException.ThrowIfNull(entry.Instance);
            entry.Instance.Validate();
            ArgumentNullException.ThrowIfNull(entry.Definition);
            if (entry.Definition.CatalogId == 0 || !entry.Definition.IsReleased)
                throw new ArgumentException("Armory rows must be released client weapons.", nameof(entries));
            if (entry.Instance.CatalogId != entry.Definition.CatalogId)
            {
                throw new ArgumentException(
                    $"Weapon instance {entry.Instance.Id} has catalog ID " +
                    $"{entry.Instance.CatalogId}, but its Armory definition has catalog ID " +
                    $"{entry.Definition.CatalogId}.",
                    nameof(entries));
            }
            if (!instanceIds.Add(entry.Instance.Id))
            {
                throw new ArgumentException(
                    $"Weapon-instance ID {entry.Instance.Id} appears more than once.",
                    nameof(entries));
            }
            weaponInstanceIdsByToken.Add(token, entry.Instance.Id);
            writer.WriteBytes(BuildRecord(token, entry));
        }
        writer.WriteByte(EndMarker);

        var packet = writer.ToArray();
        var expectedLength = checked(EmptyRosterPacketLength + entries.Count * RecordLength);
        if (packet.Length != expectedLength)
            throw new InvalidOperationException("The Armory roster has an invalid wire length.");
        return new ArmoryRoster(packet, weaponInstanceIdsByToken);
    }

    public static byte[] BuildRosterFailure(int sequence)
        => BuildFailure(GameOpcode.SceneTaskData, sequence);

    public static byte[] BuildActionSuccess(int sequence)
    {
        var writer = Begin(GameOpcode.SceneTaskAction, sequence, 0);
        // The active task callback correlates this completion with task 140; the generic ten-byte result leaves the Armory controller
        // incomplete.
        writer.WriteUInt16(TaskId);
        writer.WriteBytes(new byte[7]);
        writer.WriteByte(EndMarker);
        var packet = writer.ToArray();
        if (packet.Length != ActionPacketLength)
            throw new InvalidOperationException("The Armory action has an invalid wire length.");
        return packet;
    }

    public static byte[] BuildActionFailure(int sequence)
        => BuildFailure(GameOpcode.SceneTaskAction, sequence);

    public static byte[] BuildAppearanceInvalidation()
    {
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, GameOpcode.EntityAppearanceInvalidated);
        writer.WriteInt32(GameWireCodec.PlayerEntityId);
        return writer.ToArray();
    }

    public static byte[] BuildRecord(byte token, ArmoryRosterEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(entry.Instance);
        entry.Instance.Validate();
        ArgumentNullException.ThrowIfNull(entry.Definition);
        if (token is 0 or EndMarker or byte.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(token));
        var instance = entry.Instance;
        if (BlacksmithSpecialGain.Rises) instance = BlacksmithSpecialGain.Shown(instance);
        var definition = entry.Definition;
        if (definition.CatalogId == 0 || !definition.IsReleased)
            throw new ArgumentOutOfRangeException(nameof(entry));
        if (instance.CatalogId != definition.CatalogId)
        {
            throw new ArgumentException(
                $"Weapon instance {instance.Id} has catalog ID {instance.CatalogId}, " +
                $"but its Armory definition has catalog ID {definition.CatalogId}.",
                nameof(entry));
        }

        var writer = new NetworkPacketWriter();
        writer.WriteByte(token);

        writer.WriteUInt16(definition.CatalogId);
        writer.WriteByte(instance.AttackTemperAdjustment);
        writer.WriteByte(instance.DamageTemperAdjustment);
        writer.WriteByte(instance.DefenseTemperAdjustment);
        writer.WriteByte(instance.LifeTemperAdjustment);
        writer.WriteByte(instance.MusouTemperAdjustment);
        writer.WriteByte(instance.MaximumTemperCapacity);
        writer.WriteByte(instance.MusouTemperLevel);
        writer.WriteByte(instance.DefenseTemperLevel);
        writer.WriteByte(instance.LifeTemperLevel);
        writer.WriteByte(instance.DamageTemperLevel);
        writer.WriteByte(instance.AttackTemperLevel);
        writer.WriteByte(instance.Emblem1Override);
        writer.WriteByte(instance.Emblem6Override);

        writer.WriteByte(unchecked((byte)instance.AttackBaseValueDelta));
        writer.WriteByte(unchecked((byte)instance.DamageBaseValueDelta));
        writer.WriteByte(unchecked((byte)instance.DefenseBaseValueDelta));
        writer.WriteByte(unchecked((byte)instance.LifeBaseValueDelta));
        writer.WriteByte(unchecked((byte)instance.MusouBaseValueDelta));
        writer.WriteByte(unchecked((byte)instance.SpeedBaseValueDelta));
        writer.WriteByte(unchecked((byte)instance.JumpAbilityBaseValueDelta));
        writer.WriteByte(unchecked((byte)instance.AttackIncreaseValueDelta));
        writer.WriteByte(unchecked((byte)instance.DamageIncreaseValueDelta));
        writer.WriteByte(unchecked((byte)instance.DefenseIncreaseValueDelta));
        writer.WriteByte(unchecked((byte)instance.LifeIncreaseValueDelta));
        writer.WriteByte(unchecked((byte)instance.MusouIncreaseValueDelta));
        writer.WriteByte(instance.EmblemModificationFlags);
        writer.WriteByte(instance.UsedModificationPoints);
        writer.WriteUInt16(PackSpecialUpgrades(instance));

        writer.WriteByte(instance.Usage);
        writer.WriteByte(instance.TemperDurability);
        writer.WriteByte(instance.IsLocked ? (byte)1 : (byte)0);
        writer.WriteByte(checked((byte)((instance.ElementType << 4) | instance.ElementLevel)));
        writer.WriteByte(instance.ElementalSpecialUpgradeBars);
        writer.WriteByte(instance.ElementalDurability);
        writer.WriteByte(instance.ChiLevel);
        writer.WriteByte(instance.ChiType);
        writer.WriteByte(instance.ReservedC8);
        writer.WriteByte(instance.ReservedC9);
        writer.WriteByte(instance.StoredChiProgress);
        writer.WriteByte(instance.ReservedC11);
        if (writer.Length != RecordLength)
            throw new InvalidOperationException("The Armory row has an invalid wire length.");
        return writer.ToArray();
    }

    private static ushort PackSpecialUpgrades(WeaponInstance instance)
        => checked((ushort)(
            instance.AttackSpecialUpgrade |
            (instance.DamageSpecialUpgrade << 3) |
            (instance.DefenseSpecialUpgrade << 6) |
            (instance.LifeSpecialUpgrade << 9) |
            (instance.MusouSpecialUpgrade << 12)));

    private static byte TokenForIndex(int index)
    {
        if (index < 0 || index >= ClientWeaponCatalog.ArmoryWireCapacity)
            throw new ArgumentOutOfRangeException(nameof(index));
        var ordinal = checked((byte)(index + 1));
        return ordinal >= EndMarker ? checked((byte)(ordinal + 1)) : ordinal;
    }

    private static byte[] BuildFailure(GameOpcode opcode, int sequence)
    {
        var writer = Begin(opcode, sequence, -1);
        writer.WriteUInt16(TaskId);
        return writer.ToArray();
    }

    private static NetworkPacketWriter Begin(GameOpcode opcode, int sequence, int result)
    {
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, opcode);
        writer.WriteInt32(sequence);
        writer.WriteInt32(result);
        return writer;
    }
}
