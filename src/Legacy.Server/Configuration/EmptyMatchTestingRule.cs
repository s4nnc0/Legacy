using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>What a Confront does when its last connected player leaves.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<EmptyMatchTestingRule>))]
public enum EmptyMatchTestingRule
{
    /// <summary>The battle ends at once with no result (a draw that nobody sees).</summary>
    End,

    Continue,
}
