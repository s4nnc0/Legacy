using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>What a character's wallet reads back as.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<TestWalletTestingRule>))]
public enum TestWalletTestingRule
{
    /// <summary>The saved gold and Legacy Points.</summary>
    Off,

    /// <summary>
    /// Every read of the wallet gives at least 99 999 999 gold and at least 10 000 Legacy Points (the saved values above them as they are).
    /// </summary>
    Full,
}
