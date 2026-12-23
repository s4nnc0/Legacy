using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

[Flags]
[JsonConverter(typeof(JsonStringEnumConverter<ServerItemTestingRule>))]
public enum ServerItemTestingRule
{
    None = 0,

    /// <summary>Support items 38 / 39: Honor × 1.5 / × 2.</summary>
    Honor = 1,

    /// <summary>Elixir 45 / Herbal Elixir 46: Life every 2 s by the Life upgrades.</summary>
    Elixir = 2,

    /// <summary>Hua Tuo's Journal 44: +50 Life for a named enemy felled.</summary>
    HuaTuo = 4,

    Sashes = 8,
}
