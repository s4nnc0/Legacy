using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>What the captain of a field formation (the leader of a soldier group outside the bases) drops when a player fells it.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CaptainDropTestingRule>))]
public enum CaptainDropTestingRule
{
    /// <summary>One roll of 5: 3 a flask (kind 20), 1 a meat bun (kind 18), 1 nothing.</summary>
    Fifths,

    /// <summary>One roll of 50: 30 a flask (3 in 5), 1 a meat bun (2 %), 19 nothing.</summary>
    RareBuns,

    /// <summary>One roll of 100: 70 a flask, 13 a meat bun, 17 nothing.</summary>
    RareBuns13,

    /// <summary>One roll of 100: 70 a flask, 9 a meat bun, 21 nothing.</summary>
    RareBuns9,
}
