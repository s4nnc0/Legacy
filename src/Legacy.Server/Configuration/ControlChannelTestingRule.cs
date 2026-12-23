using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

[JsonConverter(typeof(JsonStringEnumConverter<ControlChannelTestingRule>))]
public enum ControlChannelTestingRule
{
    /// <summary>Nothing: no directory is read, no file is written, no thread; the Login read loop reads one flag.</summary>
    Off,

    Files,
}
