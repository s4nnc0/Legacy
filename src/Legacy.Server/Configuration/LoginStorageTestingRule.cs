using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>
/// What a storage failure (its IOException) at the Login server's 01:01 account login and 03:01 character creation does
/// (<see cref="Login.LoginStoragePolicy"/>).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<LoginStorageTestingRule>))]
public enum LoginStorageTestingRule
{
    /// <summary>The exception reaches the read loop, which closes the Login connection.</summary>
    Close,

    /// <summary>01:01 is answered with result -30105.</summary>
    Refuse,
}
