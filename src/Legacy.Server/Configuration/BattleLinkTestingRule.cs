using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>Whether a silent Battle connection is ever closed by the server (<see cref="Transport.BattleLink"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<BattleLinkTestingRule>))]
public enum BattleLinkTestingRule
{
    /// <summary>No limit: a Battle connection lives until the client closes it or the server retires it.</summary>
    None,

    /// <summary>
    /// The connection closes after <see cref="Transport.BattleLink.Window"/> without bytes from the client, counted from the connect.
    /// </summary>
    Idle,
}
