using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>
/// What a port's accept loop (<c>TcpService.RunAsync</c>: Login, Game, Battle and the launcher manifest) does when an accept fails while
/// the server is not stopping.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<AcceptErrorsTestingRule>))]
public enum AcceptErrorsTestingRule
{
    /// <summary>The first failure that is not the server's own stop ends that port's accept loop with no line.</summary>
    Stop,

    Continue,
}
