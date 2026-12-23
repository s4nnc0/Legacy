using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>Whether <c>ConsoleLog</c> escapes the control characters of a line before it writes it.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<LogEscapeTestingRule>))]
public enum LogEscapeTestingRule
{
    /// <summary>The line is written as given, a client's string in it included.</summary>
    Off,

    Control,
}
