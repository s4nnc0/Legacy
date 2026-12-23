using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>How the ordinary bases of a melee battle get their types.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<BaseTypesTestingRule>))]
public enum BaseTypesTestingRule
{
    /// <summary>Kind + 1: Captain, Troops, Tower, Officer by the pair index; a layout is the same every battle, no Tank.</summary>
    Kind,

    /// <summary>Drawn for every battle.</summary>
    Pairs,
}
