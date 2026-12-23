using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>Whether the Login server accepts only an updated client (<see cref="Login.ClientBuildCheck"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ClientBuildTestingRule>))]
public enum ClientBuildTestingRule
{
    /// <summary>02:04 and 01:01 are answered whatever the version.</summary>
    Any,

    /// <summary>
    /// 02:04 with a version below <see cref="Login.ClientBuildCheck.Required"/> is answered -42402, and an 01:01 on a connection whose
    /// 02:04 did not pass is refused before the account is read.
    /// </summary>
    Updated,
}
