using System.Buffers.Binary;

namespace Legacy.Server.Battle;

/// <summary>Campaign's unmodified weapon gauge.</summary>
internal sealed partial class BattleMusouGauge(ushort maximum, bool[] musouMotions)
{
    /// <summary>Gain per accepted hostile hit.</summary>
    public const ushort HitGain = 10;
    public const ushort WireMaximum = 700;
    public ushort Maximum { get; private set; } = maximum <= WireMaximum ? maximum : throw new ArgumentOutOfRangeException(nameof(maximum));
    public ushort Value { get; private set; }
    public bool Active { get; private set; }

    /// <summary>Ticks of the next Musou that are not drained.</summary>
    public uint DrainCredit { get; set; }
    private uint? _lastActionTime;
    private uint _startedAt;

    public bool ObserveAction(ClientActionEvent action)
    {
        if (action.Role != 0)
            return false;
        if (_lastActionTime is { } previous && ((action.ActionValue - previous) & 0x1FFFF) >= 0x10000)
            return false;
        _lastActionTime = action.ActionValue;
        var wasActive = Active;
        if (SpiritMotions is { } spiritMotions) Active = action.Motion < spiritMotions.Length && spiritMotions[action.Motion]; else
        Active = action.Motion < musouMotions.Length && musouMotions[action.Motion];
        if (Active && !wasActive)
            _startedAt = action.ActionValue;
        if (wasActive && !Active)
        {
            var elapsed = (action.ActionValue - _startedAt) & 0x1FFFF;
            var charged = elapsed > DrainCredit ? elapsed - DrainCredit : 0;
            DrainCredit = 0;
            Value = (ushort)Math.Max(0, (long)Value - charged);
        }
        return wasActive && !Active;
    }

    /// <summary>Call after damage validation, never for rejected, friendly, dead-role or replayed hits.</summary>
    public bool GainForAcceptedHit(byte attacker)
    {
        if (attacker != 0 || Active || Value >= Maximum)
            return false;
        Value = (ushort)Math.Min(Maximum, Value + HitGain);
        return true;
    }

    /// <summary>Percent of the gauge gained per percent of Life lost.</summary>
    public const int DamageGainPercent = 100;

    /// <summary>The gain of a hit taken: refused while Musou runs, when full or for no loss; never above the maximum.</summary>
    public bool GainForDamageTaken(int lifeLost, int lifeMaximum)
    {
        if (Active || Value >= Maximum || lifeLost <= 0 || lifeMaximum <= 0)
            return false;
        var gain = Math.Max(1, (int)Math.Ceiling((double)Maximum * lifeLost * DamageGainPercent / (lifeMaximum * 100.0)));
        Value = (ushort)Math.Min(Maximum, Value + gain);
        return true;
    }

    public void Withdrawn(bool full)
    {
        StopCharge();
        Active = false;
        DrainCredit = 0;
        Value = full ? Maximum : (ushort)0;
    }

    public static byte[] BuildUpdate(int sequence, byte role, ushort value)
    {
        if (role >= 128 || value > WireMaximum)
            throw new ArgumentOutOfRangeException(nameof(value));
        var packet = new byte[11];
        packet[0] = 0x65;
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(1), sequence);
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(7), 38u | ((uint)role << 7) | ((uint)value << 14));
        return packet;
    }
}

public sealed partial class BattleMusouCatalog
{
    private readonly byte[] _weapons;
    private readonly bool[][] _motions;
    private static BattleMusouCatalog? _current;
    public const int WeaponStride = 30;
    public const int ActionSets = 255;
    public const int ActionDataOffset = 0x13F4;

    internal BattleMusouCatalog(ReadOnlySpan<byte> weapons, ReadOnlySpan<byte> actions)
    {
        if (weapons.Length < 4)
            throw new InvalidDataException("Musou weapon table is truncated.");
        var count = BinaryPrimitives.ReadInt32LittleEndian(weapons);
        if (count is <= 0 or > 542 || weapons.Length < 4 + count * WeaponStride - 1)
            throw new InvalidDataException("Musou weapon records are truncated or unsupported.");
        if (actions.Length < ActionDataOffset || !actions[..8].SequenceEqual("ACTT0001"u8))
            throw new InvalidDataException("Musou action table must be ACTT0001.");
        _weapons = new byte[count * WeaponStride];
        weapons.Slice(4, Math.Min(_weapons.Length, weapons.Length - 4)).CopyTo(_weapons);
        _motions = new bool[ActionSets][];
        for (var set = 0; set < ActionSets; set++)
        {
            var relative = BinaryPrimitives.ReadUInt32LittleEndian(actions.Slice(8 + set * 20 + 8));
            var offset = (long)ActionDataOffset + relative;
            if (offset > actions.Length - 106 * 32)
                throw new InvalidDataException($"Musou action set {set} is out of bounds.");
            var motions = new bool[256];
            for (var motion = 150; motion < 256; motion++)
                motions[motion] = (BinaryPrimitives.ReadUInt32LittleEndian(
                    actions.Slice((int)offset + (motion - 150) * 32 + 4)) & 0x0C) != 0;
            _motions[set] = motions;
        }
    }

    public static void Load(string clientRoot)
    {
        var weapons = Path.Combine(clientRoot, "LoadData", "4002", "00000002.bin");
        var actions = Path.Combine(clientRoot, "LoadData", "0006", "ct000000.bin");
        _current = new BattleMusouCatalog(File.ReadAllBytes(weapons), File.ReadAllBytes(actions));
    }

    internal static BattleMusouGauge? ForWeapon(ushort weapon, byte gender) => _current?.Create(weapon, gender);

    internal BattleMusouGauge? Create(ushort weapon, byte gender)
    {
        if (weapon >= _weapons.Length / WeaponStride)
            return null;
        var record = _weapons.AsSpan(weapon * WeaponStride, WeaponStride);
        var set = (int)record[18];
        if (set is >= 69 and <= 172 && gender == 1)
            set++;
        return set < ActionSets && record[21] != 0 ? new BattleMusouGauge(record[21], _motions[set]) { ActionSet = set } : null;
    }
}
