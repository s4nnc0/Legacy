using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>
/// The Life the server gives in a battle, one source per flag (<see cref="Battle.ArenaMatch"/>): <c>"heal": "recoveryGuard"</c>.
/// </summary>
[Flags]
[JsonConverter(typeof(JsonStringEnumConverter<HealTestingRule>))]
public enum HealTestingRule
{
    None = 0,

    /// <summary>Every two seconds, players in friendly bases recover maximum Life × intact urns × base factor / 320.</summary>
    Bases = 1,

    /// <summary>
    /// Protect (29, "REGEN PLAYERS"): every 2 s each living teammate of the user below its maximum gets ⌊L/2⌋ + 1 Life, L its Life upgrades
    /// in the battle; the user nothing.
    /// </summary>
    Protect = 2,

    /// <summary>Sacrifice (37): the teammates as under Protect; the user loses ⌊L/2⌋ + 1 Life every 2 s, never below 1.</summary>
    Sacrifice = 4,

    /// <summary>
    /// Recovery Guard (38, "STRONG SHIELD"): a blocked hit (C2S 46) gives back a fiftieth of the maximum Life, at least 1, instead of a
    /// twentieth.
    /// </summary>
    RecoveryGuard = 8,

    /// <summary>Rally (20): every 2 s each living NPC of the user's team below its maximum shows 8 Life more.</summary>
    Rally = 16,

    BasesByLife = 32,
}
