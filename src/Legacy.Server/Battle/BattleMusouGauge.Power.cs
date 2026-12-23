using System.Buffers.Binary;

namespace Legacy.Server.Battle;

/// <summary>The power of every move, read from the client's ACTT (LoadData/0006/ct000000.bin).</summary>
public static class BattleMusouPower
{
    public const int AttackTableOffset = 0xC1C8C;
    public const int AttackRecordLength = 0x34;
    public const int AttackRecords = 0x7FF;
    public const int PowerOffset = 0x0C;

    private static byte[][]? _motions;
    private static byte[]? _attacks;

    public static bool Loaded => _motions is not null;

    public static void Load(string clientRoot) =>
        Load(File.ReadAllBytes(Path.Combine(clientRoot, "LoadData", "0006", "ct000000.bin")));

    internal static void Load(ReadOnlySpan<byte> actions)
    {
        if (actions.Length < BattleMusouCatalog.ActionDataOffset || !actions[..8].SequenceEqual("ACTT0001"u8))
            throw new InvalidDataException("Musou power table must be ACTT0001.");
        var motions = new byte[BattleMusouCatalog.ActionSets][];
        for (var set = 0; set < BattleMusouCatalog.ActionSets; set++)
        {
            var relative = BinaryPrimitives.ReadUInt32LittleEndian(actions.Slice(8 + set * 20 + 8));
            var offset = (long)BattleMusouCatalog.ActionDataOffset + relative;
            if (offset > actions.Length - 106 * 32)
                throw new InvalidDataException($"Musou power set {set} is out of bounds.");
            var powers = new byte[256];
            for (var motion = 150; motion < 256; motion++)
                powers[motion] = actions[(int)offset + (motion - 150) * 32 + PowerOffset];
            motions[set] = powers;
        }
        byte[]? attacks = null;
        if (actions.Length >= AttackTableOffset + AttackRecords * AttackRecordLength)
        {
            attacks = new byte[AttackRecords];
            for (var id = 0; id < AttackRecords; id++)
                attacks[id] = actions[AttackTableOffset + id * AttackRecordLength + PowerOffset];
        }
        _motions = motions;
        _attacks = attacks;
    }

    internal static void Unload() => (_motions, _attacks) = (null, null);

    /// <summary>The power of a reported hit for an action set.</summary>
    public static int Of(int set, ClientHitDetail hit)
    {
        if (_motions is not { } motions || set < 0 || set >= motions.Length)
            return -1;
        if (hit.AttackId < ClientHitDetail.NoAttack)
            return _attacks is { } attacks ? attacks[hit.AttackId] : -1;
        return hit.Motion >= 150 ? motions[set][hit.Motion] : 0;
    }

    public static int Gain(int power, int totalMusou, int upgrades) =>
        power <= 0 || totalMusou <= 0 ? 0 : power * totalMusou / 1000 * (3 + Math.Clamp(upgrades, 0, 5)) / 3;
}

internal sealed partial class BattleMusouGauge
{
    /// <summary>The ACTT action set of the weapon (weapon row byte 18, +1 for a female character in sets 69..172).</summary>
    public int ActionSet { get; init; } = -1;

    /// <summary>The Musou flask upgrades; the bootstrap's weapon caps keep it 0.</summary>
    public int MusouUpgrades { get; set; }

    /// <summary>The gain of an accepted hit by role 0 on one enemy.</summary>
    public bool GainForHit(int power, out int gain)
    {
        gain = power < 0 ? HitGain : BattleMusouPower.Gain(power, Maximum, MusouUpgrades);
        if (Active || Value >= Maximum || gain <= 0)
            return false;
        Value = (ushort)Math.Min(Maximum, Value + gain);
        return true;
    }

    /// <summary>Musou per second while the player holds L with a gauge that is not full.</summary>
    public const int ChargePerSecond = 4;

    /// <summary>
    /// The charge stance: L pressed with a gauge that is not full gives motion 120; the stance holds while L is held and the gauge is not
    /// full, and 120, 121 and 126 share it.
    /// </summary>
    internal static bool IsChargeMotion(byte motion) => motion is 120 or 121 or 126;

    private DateTimeOffset? _chargeSince;
    private int _chargeGranted;
    private uint? _lastChargeAction;

    public bool Charging => _chargeSince is not null;

    /// <summary>Role 0's action report: a charge motion starts the charge, any other motion ends it.</summary>
    public void ObserveCharge(ClientActionEvent action, DateTimeOffset now)
    {
        if (action.Role != 0)
            return;
        if (_lastChargeAction is { } previous && ((action.ActionValue - previous) & 0x1FFFF) >= 0x10000)
            return;
        _lastChargeAction = action.ActionValue;
        if (IsChargeMotion(action.Motion) && !Active && Value < Maximum)
        {
            if (_chargeSince is null)
                (_chargeSince, _chargeGranted) = (now, 0);
        }
        else
            StopCharge();
    }

    /// <summary>Adds what the charge owes up to now; true when the gauge rose (the caller sends event 38).</summary>
    public bool ChargeTick(DateTimeOffset now)
    {
        if (_chargeSince is not { } since)
            return false;
        if (Active || Value >= Maximum)
        {
            StopCharge();
            return false;
        }
        var due = (int)Math.Floor((now - since).TotalSeconds * ChargePerSecond);
        var delta = due - _chargeGranted;
        if (delta <= 0)
            return false;
        _chargeGranted = due;
        Value = (ushort)Math.Min(Maximum, Value + delta);
        if (Value >= Maximum)
            StopCharge();
        return true;
    }

    public void StopCharge() => (_chargeSince, _chargeGranted) = (null, 0);

    /// <summary>A server-side cost (the Elemental Guard's counter); never below 0.</summary>
    public void Spend(int amount) => Value = (ushort)Math.Max(0, Value - Math.Max(0, amount));
}
