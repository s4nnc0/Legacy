using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>Whether the fill-in AI officers take and deal hits.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<FillInCombatTestingRule>))]
public enum FillInCombatTestingRule
{
    /// <summary>Hits on and by a fill-in are counted and change nothing.</summary>
    Off,

    /// <summary>A fill-in has the server's Life (its world weapon's).</summary>
    On,
}
