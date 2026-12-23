using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>How many warning lines of one kind <c>ConsoleLog</c> writes a second.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<LogLineBudgetTestingRule>))]
public enum LogLineBudgetTestingRule
{
    /// <summary>Every warning line is written.</summary>
    Off,

    /// <summary>
    /// At most one WARN line of each kind a second, and at most <see cref="Diagnostics.LogLineBudget.LinesPerSecond"/> WARN lines a second
    /// of every kind together.
    /// </summary>
    PerSource,
}
