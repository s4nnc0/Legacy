using Legacy.Server.Domain;

namespace Legacy.Server.Battle;

/// <summary>The testing arsenal.</summary>
public sealed class WeaponArsenal
{
    /// <summary>The weapon-list Status that allows every level: 13, Perimeter General (text 24:143).</summary>
    public const byte Status = 13;

    private readonly HashSet<string> _names;
    private readonly bool _everyone;
    private readonly bool[] _listed;

    private WeaponArsenal(WeaponLoanPolicy policy, IReadOnlyList<ClientWeaponDefinition> sample, IReadOnlyList<string> names)
    {
        Policy = policy;
        Sample = sample;
        _everyone = names.Contains("*");
        _names = new HashSet<string>(names.Where(name => name != "*"), StringComparer.OrdinalIgnoreCase);
        _listed = new bool[ushort.MaxValue + 1];
        foreach (var definition in sample)
            _listed[definition.CatalogId] = true;
    }

    public static WeaponArsenal None { get; } = new(WeaponLoanPolicy.None, [], []);

    public WeaponLoanPolicy Policy { get; }

    /// <summary>The page's weapons in line order, one per line.</summary>
    public IReadOnlyList<ClientWeaponDefinition> Sample { get; }

    public bool IsOff => Sample.Count == 0 || !_everyone && _names.Count == 0;

    public IReadOnlyCollection<string> Names => _everyone ? ["*"] : _names;

    /// <summary>Whether the character's lists carry the arsenal.</summary>
    public bool Applies(Character? character) =>
        character is not null && !IsOff && (_everyone || _names.Contains(character.Name));

    /// <summary>Whether a weapon is on the arsenal page.</summary>
    public bool Lists(ushort catalogId) => _listed[catalogId];

    public static WeaponArsenal Build(ClientWeaponCatalog catalog, WeaponLoanPolicy policy, IReadOnlyList<string> names,
        Configuration.ArsenalRankTestingRule rank)
    {
        if (!Enum.IsDefined(rank))
            throw new ArgumentOutOfRangeException(nameof(rank), rank, "testing.arsenalRank must be mixed or six.");
        if (rank != Configuration.ArsenalRankTestingRule.Six)
            return Build(catalog, policy, names);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(names);
        if (policy.IsOff || names.Count == 0)
            return None;
        var sample = new List<ClientWeaponDefinition>(policy.Lines.Count);
        foreach (var line in policy.Lines)
        {
            var id = line.AtOrBelow(WeaponLine.Ranks - 1);
            if (id != 0 && catalog.TryGet(id, out var definition))
                sample.Add(definition);
        }
        return new WeaponArsenal(policy, sample, names);
    }

    public static WeaponArsenal Build(ClientWeaponCatalog catalog, WeaponLoanPolicy policy, IReadOnlyList<string> names)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(names);
        if (policy.IsOff || names.Count == 0)
            return None;
        var sample = new List<ClientWeaponDefinition>(policy.Lines.Count);
        for (var index = 0; index < policy.Lines.Count; index++)
        {
            var id = policy.Lines[index].AtOrBelow(index % WeaponLine.Ranks);
            if (id != 0 && catalog.TryGet(id, out var definition))
                sample.Add(definition);
        }
        return new WeaponArsenal(policy, sample, names);
    }
}
