using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

[JsonConverter(typeof(JsonStringEnumConverter<ArmorySlotsTestingRule>))]
public enum ArmorySlotsTestingRule
{
    /// <summary>4 weapons, the one Armory a new character's House holds.</summary>
    Four,

    /// <summary>
    /// 71 weapons for every character: the 72 records of the client's lists less the place of the 0x48 end mark that every list of this
    /// server writes after its last record.
    /// </summary>
    Max,
}
