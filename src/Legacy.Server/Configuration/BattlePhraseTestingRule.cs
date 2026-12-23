using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>The voice phrases only the server can start.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<BattlePhraseTestingRule>))]
public enum BattlePhraseTestingRule
{
    /// <summary>The server sends no phrase; the client still shows the K.O. phrase itself at a withdrawal.</summary>
    Off,

    Server,
}
