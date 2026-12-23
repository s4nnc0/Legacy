using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

[JsonConverter(typeof(JsonStringEnumConverter<AiSeedTestingRule>))]
public enum AiSeedTestingRule
{
    /// <summary>
    /// 05:01 and 02:7D carry 8 bytes (the sequence and result 0): the seeds stay 0, x is 0 on every frame and every roll with a chance
    /// above 0 passes.
    /// </summary>
    Zero,

    /// <summary>
    /// 05:01 carries 24 bytes and 02:7D 20 bytes (the sequence, result 0, state, mult, inc), so the client's rolls take their own chances.
    /// </summary>
    Seeded,
}
