using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>How long a Login connection may live (<see cref="Transport.LoginLink"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<LoginLinkTestingRule>))]
public enum LoginLinkTestingRule
{
    /// <summary>Ten minutes from the connect, whatever the client does.</summary>
    Fixed,

    /// <summary>
    /// No total limit: the connection closes after <see cref="Transport.LoginLink.Window"/> without a read, counted from the connect.
    /// </summary>
    Idle,
}
