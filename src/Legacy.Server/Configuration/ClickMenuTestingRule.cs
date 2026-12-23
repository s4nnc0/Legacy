using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>When the server forgets that a furniture menu (0A0E → 0A01) is open (<see cref="Game.PacketHooks"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ClickMenuTestingRule>))]
public enum ClickMenuTestingRule
{
    /// <summary>Only at a scene change, a login or the few handlers that close it.</summary>
    Sticky,

    CloseOnReady,
}
