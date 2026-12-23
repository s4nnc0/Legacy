using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>Which items Battle Preparations lends for a PvP battle besides the character's own.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ItemLoanTestingRule>))]
public enum ItemLoanTestingRule
{
    /// <summary>Only the items the character holds (retail).</summary>
    Off,

    /// <summary>
    /// Every special item (501, a page per opening) and every support item (39) the client names; nothing is saved or spent.
    /// </summary>
    All,

    /// <summary>
    /// The same list at every opening: the 66 base special items (every effect; the mixed items and Spirits combine them) and every support
    /// item; nothing is saved or spent.
    /// </summary>
    Base,
}
