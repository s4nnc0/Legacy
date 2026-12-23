using System.Buffers.Binary;

namespace Legacy.Server.Battle;

/// <summary>
/// Whether the victim's client gave a reported hit of an NPC or of a lieutenant the fire element, judged without the attacker's own action
/// set.
/// </summary>
public static class BattleHitFire
{
    /// <summary>Every action set an NPC can have.</summary>
    public static ReadOnlySpan<int> NpcSets => NpcSetList;

    private static readonly int[] NpcSetList = [.. Enumerable.Range(0, 64), 213, 214, 229, 230, 231, 232];

    /// <summary>A weapon row's action set, 30-byte rows after a count (the rows <see cref="BattleMusouCatalog"/> reads).</summary>
    public const int WeaponSetOffset = 18;

    public const int FirstGenderedSet = 69, LastGenderedSet = 172;

    private static byte[]? _weaponSets;

    /// <summary>
    /// What the loaded ACTT makes fire, read once with the weapon rows for the start line; null when no ACTT was loaded then.
    /// </summary>
    public static (string NpcMotions, int Attacks)? TableFire { get; private set; }

    public static bool Loaded => _weaponSets is not null;

    /// <summary>The weapon rows read (0 when none is loaded).</summary>
    public static int Weapons => _weaponSets?.Length ?? 0;

    public static void Load(string clientRoot) =>
        Load(File.ReadAllBytes(Path.Combine(clientRoot, "LoadData", "4002", "00000002.bin")));

    internal static void Load(ReadOnlySpan<byte> weapons)
    {
        if (weapons.Length < 4)
            throw new InvalidDataException("The weapon rows are truncated.");
        var count = BinaryPrimitives.ReadInt32LittleEndian(weapons);
        if (count is <= 0 or > 542 || weapons.Length < 4 + count * BattleMusouCatalog.WeaponStride - 1)
            throw new InvalidDataException("The weapon rows are truncated or unsupported.");
        var sets = new byte[count];
        for (var weapon = 0; weapon < count; weapon++)
            sets[weapon] = weapons[4 + weapon * BattleMusouCatalog.WeaponStride + WeaponSetOffset];
        _weaponSets = sets;
        TableFire = BattleMoveElements.Loaded ? (string.Join(", ", FireMotions(NpcSets)), FireAttacks()) : null;
    }

    internal static void Unload() => (_weaponSets, TableFire) = (null, null);

    /// <summary>
    /// The sets a lieutenant with <paramref name="weapon"/> can have: its row's set, and the set after it for 69..172 (the gender the
    /// server does not hold).
    /// </summary>
    public static int SetsOfWeapon(ushort weapon, Span<int> sets)
    {
        if (_weaponSets is not { } rows || weapon >= rows.Length || rows[weapon] >= BattleMusouCatalog.ActionSets || sets.Length < 2)
            return 0;
        var set = (int)rows[weapon];
        sets[0] = set;
        if (set is < FirstGenderedSet or > LastGenderedSet)
            return 1;
        sets[1] = set + 1;
        return 2;
    }

    public enum Verdict { None, Fire, NotJudged }

    /// <summary>The verdict of a reported hit over <paramref name="sets"/>, and why.</summary>
    public static (Verdict Verdict, string Why) Judge(ReadOnlySpan<int> sets, ClientHitDetail hit)
    {
        if (!BattleMoveElements.Loaded)
            return (Verdict.NotJudged, "no ACTT");
        if (sets.IsEmpty)
            return (Verdict.NotJudged, "no action set");
        if (hit.AttackId >= ClientHitDetail.NoAttack && hit.Motion < 150)
            return (Verdict.NotJudged, "a motion below 150 has no row");
        // An attack record is the same for every set: one set judges it.
        var judged = hit.AttackId < ClientHitDetail.NoAttack ? sets[..1] : sets;
        int fire = 0, own = 0, none = 0, carrier = 0;
        foreach (var set in judged)
        {
            var move = BattleMoveElements.Of(set, hit);
            if (!move.Known)
                return (Verdict.NotJudged, "no row");
            if (move.Natural == BattleMoveElements.Fire)
            {
                fire++;
                own++;
            }
            else if (move.Natural < 0 && move.TrueMusou)
                fire++;
            else if (move.Natural < 0 && move.Carrier)
                carrier++;
            else
                none++;
        }
        if (fire == judged.Length)
            return (Verdict.Fire, own == fire ? "the move's own fire" : own == 0 ? "a True Musou row" : "fire in every set");
        if (none == judged.Length)
            return (Verdict.None, "no fire");
        return carrier > 0
            ? (Verdict.NotJudged, "a carrier row (the attacker's own element)")
            : (Verdict.NotJudged, "the action sets disagree");
    }

    /// <summary>The motions 150..255 whose melee row is fire in every one of <paramref name="sets"/>.</summary>
    public static IReadOnlyList<int> FireMotions(ReadOnlySpan<int> sets)
    {
        var motions = new List<int>();
        for (var motion = 150; motion < 256; motion++)
            if (Judge(sets, new ClientHitDetail((byte)motion, 0, 0, ClientHitDetail.NoAttack, 0)).Verdict == Verdict.Fire)
                motions.Add(motion);
        return motions;
    }

    /// <summary>The attack records whose verdict is fire (the same for every set).</summary>
    public static int FireAttacks()
    {
        var count = 0;
        for (var attack = 0; attack < BattleMusouPower.AttackRecords; attack++)
            if (Judge([0], new ClientHitDetail(0, 0, 0, (ushort)attack, 0)).Verdict == Verdict.Fire)
                count++;
        return count;
    }
}
