using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>What a character's second Game login does to its first (<see cref="Game.DuplicateLogins"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<DuplicateLoginTestingRule>))]
public enum DuplicateLoginTestingRule
{
    /// <summary>Both Game connections live.</summary>
    Allow,

    /// <summary>The newest Game login of a character wins.</summary>
    ReplaceOld,
}
