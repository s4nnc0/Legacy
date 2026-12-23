using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>Whether every player of a Melee Confront battle has the client's generic lieutenant.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<LieutenantTestingRule>))]
public enum LieutenantTestingRule
{
    /// <summary>No lieutenant (the server spawns none).</summary>
    Off,

    /// <summary>The generic lieutenant appears beside its master and follows.</summary>
    Appear,

    /// <summary>As Appear, and it deals and takes hits, falls, and comes back beside its master 15 s later.</summary>
    Fight,
}
