using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>The fourth u32 of the Login 03:01 creation reply (<see cref="Login.CreationKey"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CreationKeyTestingRule>))]
public enum CreationKeyTestingRule
{
    Zero,

    /// <summary>
    /// The created character's id, the value 02:07 gives the same character (its second u32) and the value of its record wire 119 in every
    /// 02:06: the client finds its own record.
    /// </summary>
    CharacterId,
}
