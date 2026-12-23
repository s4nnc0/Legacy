using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

[JsonConverter(typeof(JsonStringEnumConverter<PathArrivalMode>))]
public enum PathArrivalMode
{
    /// <summary>Every S2C 55 carries the owner's C2S 25 goal unchanged.</summary>
    Off,

    Proven,
}
