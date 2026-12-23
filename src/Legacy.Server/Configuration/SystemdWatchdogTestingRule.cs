using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>
/// Whether the server tells systemd that it serves (<see cref="Runtime.SystemdNotify"/>, the sd_notify protocol on <c>$NOTIFY_SOCKET</c>).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<SystemdWatchdogTestingRule>))]
public enum SystemdWatchdogTestingRule
{
    /// <summary>
    /// Without <c>NOTIFY_SOCKET</c> (every unit but a <c>Type=notify</c> one, and every start outside systemd) nothing is started: no
    /// thread, no socket, no line.
    /// </summary>
    Off,

    /// <summary>
    /// With <c>NOTIFY_SOCKET</c> set (a <c>Type=notify</c> unit): one dedicated thread sends READY=1 once the four ports (launcher, Login,
    /// Game, Battle) listen.
    /// </summary>
    Notify,
}
