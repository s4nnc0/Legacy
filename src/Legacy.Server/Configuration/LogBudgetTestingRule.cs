using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

[JsonConverter(typeof(JsonStringEnumConverter<LogBudgetTestingRule>))]
public enum LogBudgetTestingRule
{
    /// <summary>No limit: every line the packet logs choose is written.</summary>
    None,

    /// <summary>
    /// At most 300 per-packet lines a minute per connection; past that one warning line for that connection and minute, and the lines left
    /// out are counted in a summary every 60 s.
    /// </summary>
    PerConnection,
}
