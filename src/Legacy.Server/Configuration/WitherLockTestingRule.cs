using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

[JsonConverter(typeof(JsonStringEnumConverter<WitherLockTestingRule>))]
public enum WitherLockTestingRule
{
    /// <summary>Every player but the user gains nothing; the user's own gauge still fills.</summary>
    Others,

    Everyone,
}
