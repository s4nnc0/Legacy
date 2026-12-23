using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>Where the House animals are lieutenants.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<LieutenantGateTestingRule>))]
public enum LieutenantGateTestingRule
{
    /// <summary>Battle Preparations offers them in every room and the bootstrap carries a chosen one.</summary>
    Off,

    /// <summary>Only where the server spawns lieutenants: a Melee Confront room off map 20.</summary>
    Confront,
}
