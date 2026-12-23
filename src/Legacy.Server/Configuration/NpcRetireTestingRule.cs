using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>Which quiet NPC groups streaming may take back.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<NpcRetireTestingRule>))]
public enum NpcRetireTestingRule
{
    /// <summary>By the group's home (its authored place): a group far from its home leaves even beside a player.</summary>
    Home,

    Seen,
}
