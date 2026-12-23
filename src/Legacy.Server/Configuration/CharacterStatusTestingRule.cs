using System.Text.Json;
using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>The Status (rank) the client holds for the player.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CharacterStatusTestingRule>))]
public enum CharacterStatusTestingRule
{
    None,

    /// <summary>Status 13, Perimeter General, in every packet that carries the player's Status, so the client holds one value.</summary>
    PerimeterGeneral,
}

/// <summary>The configuration's names of <see cref="CharacterStatusTestingRule"/>, for the refusal of an undefined value.</summary>
public static class CharacterStatusTestingRules
{
    public static string Allowed
    {
        get
        {
            var names = Enum.GetNames<CharacterStatusTestingRule>().Select(JsonNamingPolicy.CamelCase.ConvertName).ToArray();
            return names.Length < 2 ? string.Concat(names) : $"{string.Join(", ", names[..^1])} or {names[^1]}";
        }
    }
}
