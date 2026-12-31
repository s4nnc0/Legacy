using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

/// <summary>
/// A weapon line of table 4 (LoadData/4003/0000.bin): one family and variant, its six ranks at catalog ids 12 × (family − 1) + 6 × variant
/// + 1 + rank.
/// </summary>
public sealed record WeaponLine(byte Family, byte Variant, IReadOnlyList<ushort> Ids)
{
    public const int Ranks = 6;

    public static ushort IdOf(int family, int variant, int rank) => checked((ushort)(12 * (family - 1) + 6 * variant + 1 + rank));

    /// <summary>The lent id of <paramref name="rank"/>, or the nearest lent rank below it, or the lowest lent rank.</summary>
    public ushort AtOrBelow(int rank)
    {
        for (var candidate = Math.Min(rank, Ranks - 1); candidate >= 0; candidate--)
            if (Ids[candidate] != 0)
                return Ids[candidate];
        return Ids.FirstOrDefault(id => id != 0);
    }
}

/// <summary>
/// The weapons Battle Preparations may lend (<see cref="WeaponTestingSet"/>): built once at start from the client's own tables and shared
/// read-only by every session.
/// </summary>
public sealed class WeaponLoanPolicy
{
    public const int Families = 30;
    public const byte CorruptionFamily = 31;
    internal const int MaximumId = 432;

    private readonly bool[] _allowed;
    private readonly WeaponLine?[] _lineOf;

    private WeaponLoanPolicy(WeaponTestingSet set, IReadOnlyList<WeaponLine> lines, IReadOnlyList<string> excluded)
    {
        Set = set;
        Lines = lines;
        Excluded = excluded;
        _allowed = new bool[MaximumId + 1];
        _lineOf = new WeaponLine?[MaximumId + 1];
        foreach (var line in lines)
            foreach (var id in line.Ids.Where(id => id != 0))
            {
                _allowed[id] = true;
                _lineOf[id] = line;
            }
        Count = _allowed.Count(value => value);
    }

    public static WeaponLoanPolicy None { get; } = new(WeaponTestingSet.Off, [], []);

    public WeaponTestingSet Set { get; }
    public IReadOnlyList<WeaponLine> Lines { get; }
    public IReadOnlyList<string> Excluded { get; }
    public int Count { get; }
    public bool IsOff => Count == 0;

    public bool Allows(ushort catalogId) => catalogId < _allowed.Length && _allowed[catalogId];

    public WeaponLine? LineOf(ushort catalogId) => catalogId < _lineOf.Length ? _lineOf[catalogId] : null;

    /// <summary>
    /// The weapon rows of <paramref name="catalog"/> a battle can carry for both sexes: an action set with a Musou gauge.
    /// </summary>
    public static bool PlayableInBattle(ushort catalogId) =>
        BattleMusouCatalog.ForWeapon(catalogId, 0) is { ActionSet: >= 69 and <= 204 } &&
        BattleMusouCatalog.ForWeapon(catalogId, 1) is { ActionSet: >= 69 and <= 204 };

    /// <summary>The lines only the expanded client completes: 26/1 and 32..34.</summary>
    public static bool IsAddition(int family, int variant) => (family, variant) == (26, 1) || family is >= 32 and <= 34;

    public static WeaponLoanPolicy Build(ClientWeaponCatalog catalog, WeaponTestingSet set, Func<ushort, bool> playable)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(playable);
        if (set == WeaponTestingSet.Off || catalog.IsEmpty)
            return None;
        var lines = new List<WeaponLine>();
        var excluded = new List<string>();
        void Add(int family, int variant)
        {
            if (IsAddition(family, variant) &&
                !(catalog.TryGet(WeaponLine.IdOf(family, variant, 0), out var first) && first.IsReleased))
                return;
            var ids = new ushort[WeaponLine.Ranks];
            for (var rank = 0; rank < WeaponLine.Ranks; rank++)
            {
                var id = WeaponLine.IdOf(family, variant, rank);
                if (!catalog.TryGet(id, out var definition) || (definition.ModelFamily & 0xFF) != family ||
                    definition.ModelFamily >> 8 != variant || definition.Rank != rank)
                {
                    excluded.Add($"{id} (table 4 does not name {family}/{variant} rank {rank})");
                    continue;
                }
                if (!(ParticipantLoadout.IsPlayerWeapon(id) || IsAddition(family, variant)) || !playable(id))
                {
                    excluded.Add($"{id} (no action set or Musou gauge for both sexes)");
                    continue;
                }
                if (set == WeaponTestingSet.Released && (!definition.IsReleased || rank > 4))
                    continue;
                ids[rank] = id;
            }
            if (ids.Any(id => id != 0))
                lines.Add(new WeaponLine((byte)family, (byte)variant, ids));
        }
        for (var family = 1; family <= Families; family++)
            for (var variant = 0; variant <= 1; variant++)
                Add(family, variant);
        if (set == WeaponTestingSet.PlayableWithCorruption)
            Add(CorruptionFamily, 0);
        for (var family = 32; family <= 34; family++)
            for (var variant = 0; variant <= 1; variant++)
                Add(family, variant);
        return new WeaponLoanPolicy(set, lines, excluded);
    }
}
