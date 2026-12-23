using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>How many named officers of each side carry a weapon or gear chest in a PvP battle (<see cref="Battle.ArenaMatch"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ChestOfficersTestingRule>))]
public enum ChestOfficersTestingRule
{
    /// <summary>Two officers of each side, drawn at the first fall from the side's field and supply officers.</summary>
    Table,

    /// <summary>No officer carries a chest and no roll is drawn for one; every officer drops as one without a chest.</summary>
    None,
}
