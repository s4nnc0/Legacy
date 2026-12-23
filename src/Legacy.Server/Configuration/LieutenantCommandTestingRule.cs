using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>What the lieutenant-call key does.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<LieutenantCommandTestingRule>))]
public enum LieutenantCommandTestingRule
{
    /// <summary>Nothing (the call is only logged).</summary>
    Off,

    /// <summary>Each call turns the command Attack → Capture → Wait → Attack (S2C 27 to the master).</summary>
    Call,
}
