using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>The lieutenants' skills.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<LieutenantSkillsTestingRule>))]
public enum LieutenantSkillsTestingRule
{
    /// <summary>No lieutenant has a skill (block bytes 57..59 are 0), and a skill's hit is scored as any lieutenant hit.</summary>
    Off,

    /// <summary>
    /// Every lieutenant of the catalog carries three skills, and the server scores their hits: Heal +50 Life, Rage a full gauge, Awe an
    /// empty one.
    /// </summary>
    Table,
}
