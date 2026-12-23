using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>Whether the selected test-period mount or bodyguard is kept per character.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CompanionAssignmentsTestingRule>))]
public enum CompanionAssignmentsTestingRule
{
    Transient,
    Saved,
}
