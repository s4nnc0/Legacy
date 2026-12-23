using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

[JsonConverter(typeof(JsonStringEnumConverter<MarketPanelTestingRule>))]
public enum MarketPanelTestingRule
{
    /// <summary>Before the handlers after it in the chain.</summary>
    SwallowFirst,

    /// <summary>Only when no other handler answers it, just before the dispatch would end the connection.</summary>
    SwallowLast,
}
