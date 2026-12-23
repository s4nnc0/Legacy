using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>Where a lieutenant's event 29 puts it.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<LieutenantPlaceTestingRule>))]
public enum LieutenantPlaceTestingRule
{
    /// <summary>On the layout's companion row (about 15..22 authored units from the start object).</summary>
    Row,

    /// <summary>Beside its master: the master's place at its first appearance, the last reported place for a late seat.</summary>
    Master,
}
