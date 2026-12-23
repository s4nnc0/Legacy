using Legacy.Server.Domain;

namespace Legacy.Server.Persistence;

/// <summary>The testing arsenal's single real copy per character.</summary>
public interface ITestingArsenalRepository
{
    /// <summary>
    /// Equips a weapon of <paramref name="catalogId"/>: the character's own copy of it (its arsenal copy is then dropped), else its arsenal
    /// copy, else a fresh copy that replaces the arsenal copy.
    /// </summary>
    Character? EquipArsenalWeapon(int accountId, int characterId, ushort catalogId, byte catalogRank);

    /// <summary>
    /// Drops every arsenal copy <paramref name="keeps"/> refuses (character, catalog id), equipping the character's lowest own copy when
    /// the dropped copy was equipped.
    /// </summary>
    IReadOnlyList<string> ReleaseArsenalCopies(Func<Character, ushort, bool> keeps);

    /// <summary>Saves one weapon trade of the character (<see cref="WeaponTrade"/>) whole or not at all.</summary>
    WeaponTradeResult TradeWeapons(int accountId, int characterId, DateTimeOffset characterCreatedAt, WeaponTrade trade);
}
