using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>Whether two characters may have the same name (<see cref="Login.SameName"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SameNameTestingRule>))]
public enum SameNameTestingRule
{
    /// <summary>A name is unique in the whole storage.</summary>
    Off,

    /// <summary>A name is unique for each origin 1..59, on one account too.</summary>
    Retail,
}
