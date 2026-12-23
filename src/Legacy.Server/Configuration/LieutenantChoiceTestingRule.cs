using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>What Battle Preparations → Lieutenants offers.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<LieutenantChoiceTestingRule>))]
public enum LieutenantChoiceTestingRule
{
    /// <summary>An empty list: every player has the client's generic lieutenant.</summary>
    Off,

    /// <summary>Three lent lieutenants: Officer, Clerk, and an Officer with the seat's weapon; nothing is saved.</summary>
    Catalog,

    /// <summary>
    /// The three of Catalog and the House's animals (Tiger, Wolf, Bear, Panda, Fox, Deer, Elephant) as lieutenants that fight beside their
    /// master (types 2..8); nothing is saved.
    /// </summary>
    House,
}
