using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>Buying, selling and discarding weapons for gold (<see cref="Game.WeaponShop"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<WeaponShopTestingRule>))]
public enum WeaponShopTestingRule
{
    /// <summary>No weapon is sold for gold, sold back or discarded: the Blacksmith's menu, Sell ▸ Weapons and the Armory.</summary>
    Off,

    /// <summary>
    /// The Blacksmith's menu starts with Weapons (128): every rank of every line of the weapon stock for gold; the Merchant's Sell ▸
    /// Weapons (115) buys owned weapons back for gold.
    /// </summary>
    Blacksmith,
}
