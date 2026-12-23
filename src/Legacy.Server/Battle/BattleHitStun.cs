using System.Buffers.Binary;

namespace Legacy.Server.Battle;

/// <summary>
/// The motion flags the burn reads, from the client's ACTT (LoadData/0006/ct000000.bin, the table <see cref="BattleMoveElements"/> reads).
/// </summary>
public static class BattleHitStun
{
    public const uint HitReactionFlag = 0x800;
    public const uint GuardFlag = 0x10;

    private const byte ReactionBit = 1;
    private const byte GuardBit = 2;
    private const int RowLength = 20;
    private const int LowMotions = 150;

    private static byte[][]? _sets;
    private static byte[]? _any;

    public static bool Loaded => _sets is not null;

    /// <summary>The action sets the table holds (0 when it is not loaded).</summary>
    public static int Sets => _sets?.Length ?? 0;

    public static void Load(string clientRoot) =>
        Load(File.ReadAllBytes(Path.Combine(clientRoot, "LoadData", "0006", "ct000000.bin")));

    internal static void Load(ReadOnlySpan<byte> actions)
    {
        if (actions.Length < BattleMusouCatalog.ActionDataOffset || !actions[..8].SequenceEqual("ACTT0001"u8))
            throw new InvalidDataException("Hit reaction table must be ACTT0001.");
        var sets = new byte[BattleMusouCatalog.ActionSets][];
        var any = new byte[256];
        for (var set = 0; set < BattleMusouCatalog.ActionSets; set++)
        {
            var low = (long)BattleMusouCatalog.ActionDataOffset + BinaryPrimitives.ReadUInt32LittleEndian(actions.Slice(8 + set * 20));
            var high = (long)BattleMusouCatalog.ActionDataOffset + BinaryPrimitives.ReadUInt32LittleEndian(actions.Slice(8 + set * 20 + 4));
            if (low > actions.Length - LowMotions * RowLength || high > actions.Length - (256 - LowMotions) * RowLength)
                throw new InvalidDataException($"Hit reaction set {set} is out of bounds.");
            var rows = new byte[256];
            for (var motion = 0; motion < 256; motion++)
            {
                var at = motion < LowMotions ? low + motion * RowLength : high + (motion - LowMotions) * RowLength;
                var flags = BinaryPrimitives.ReadUInt32LittleEndian(actions.Slice((int)at, 4));
                var packed = (byte)(((flags & HitReactionFlag) != 0 ? ReactionBit : 0) | ((flags & GuardFlag) != 0 ? GuardBit : 0));
                rows[motion] = packed;
                any[motion] |= packed;
            }
            sets[set] = rows;
        }
        (_sets, _any) = (sets, any);
    }

    internal static void Unload() => (_sets, _any) = (null, null);

    /// <summary>The motion is a hit reaction (flag 0x800) in the action set; for a set the table does not hold, in any set.</summary>
    public static bool InHitReaction(int set, int motion) =>
        _sets is { } sets && motion is >= 0 and < 256 &&
        ((set >= 0 && set < sets.Length ? sets[set][motion] : _any![motion]) & ReactionBit) != 0;

    /// <summary>The motion is a hit reaction in at least one action set.</summary>
    public static bool InHitReactionAnySet(int motion) => _any is { } any && motion is >= 0 and < 256 && (any[motion] & ReactionBit) != 0;

    /// <summary>The motion is a guard (flag 0x10) in at least one action set.</summary>
    public static bool GuardsInAnySet(int motion) => _any is { } any && motion is >= 0 and < 256 && (any[motion] & GuardBit) != 0;
}
