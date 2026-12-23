using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

[JsonConverter(typeof(JsonStringEnumConverter<NpcLedgerMode>))]
public enum NpcLedgerMode
{
    /// <summary>No ledger state and no ledger line; the client events line is written.</summary>
    Off,

    On,
}
