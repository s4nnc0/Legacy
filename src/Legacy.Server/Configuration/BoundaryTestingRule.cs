using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

[JsonConverter(typeof(JsonStringEnumConverter<BoundaryTestingRule>))]
public enum BoundaryTestingRule
{
    /// <summary>Every hit on a Boundary Marker or a Boundary is ignored: every group keeps its LoadData owner.</summary>
    Solid,

    /// <summary>A stone has 225 Life.</summary>
    Capture,
}
