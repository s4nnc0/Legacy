using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

[JsonConverter(typeof(JsonStringEnumConverter<RelayEncodingMode>))]
public enum RelayEncodingMode
{
    /// <summary>One field per bit.</summary>
    PerBit,

    /// <summary>Fields of up to 32 bits in the same LSB-first order: the same bytes, fewer allocations.</summary>
    Chunked,
}
