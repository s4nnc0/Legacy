using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>How an account comes to exist (<see cref="Game.TestPeriodAccounts"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AccountTestingRule>))]
public enum AccountTestingRule
{
    Manual,

    /// <summary>
    /// Test period: the first login with a name nobody uses creates that account with the typed password; a known name still needs its own
    /// password.
    /// </summary>
    AutoCreate,
}

/// <summary>What a newly created character starts with (<see cref="Game.NewCharacterSetup"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<NewCharacterTestingRule>))]
public enum NewCharacterTestingRule
{
    /// <summary>The retail start: the House introduction, the outdoor introduction and the First Battle.</summary>
    Tutorial,

    Ready,
}
