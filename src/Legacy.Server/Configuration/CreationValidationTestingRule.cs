using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>What the Login 03:01 creation record may carry (<see cref="Login.CreationValidation"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CreationValidationTestingRule>))]
public enum CreationValidationTestingRule
{
    /// <summary>
    /// The record is stored as it comes: only a gender above 1 is refused (the parser's InvalidDataException closes the Login connection).
    /// </summary>
    Off,

    Retail,
}
