using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>Whether the room respects the chosen preparation limit and automatically begins at expiry.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RoomPreparationTestingRule>))]
public enum RoomPreparationTestingRule
{
    Legacy,
    Timed,
}
