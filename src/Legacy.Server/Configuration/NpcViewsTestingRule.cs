using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

[JsonConverter(typeof(JsonStringEnumConverter<NpcViewsTestingRule>))]
public enum NpcViewsTestingRule
{
    /// <summary>Every client is sent the same NPC roles 8..127.</summary>
    Shared,

    /// <summary>As <see cref="Shared"/> on the wire, byte for byte.</summary>
    Watch,

    /// <summary>Every seat holds every group, each seat with its own permutation of the NPC roles.</summary>
    Permuted,

    /// <summary>As <see cref="Permuted"/> with the battle's own NPC ids above 127.</summary>
    Shifted,

    /// <summary>
    /// Each seat its own view of the groups near its player, under its own NPC roles (each client holds only the groups of its view).
    /// </summary>
    Wide,

    Auto,
}
