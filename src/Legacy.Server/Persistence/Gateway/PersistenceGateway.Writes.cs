using Legacy.Server.Domain;

namespace Legacy.Server.Persistence.Gateway;

public sealed partial class PersistenceGateway
{
    public Character? EnsureCharacterHasWeapon(int accountId, int characterId, ushort weaponCatalogId, byte catalogRank)
    {
        Admit();
        using var request = Barrier(characterId);
        try
        {
            return _inner.EnsureCharacterHasWeapon(accountId, characterId, weaponCatalogId, catalogRank);
        }
        finally
        {
            Drop(characterId);
        }
    }

    public Character? EquipOwnedWeapon(int accountId, int characterId, int weaponInstanceId)
    {
        Admit();
        using var request = Barrier(characterId);
        try
        {
            return _inner.EquipOwnedWeapon(accountId, characterId, weaponInstanceId);
        }
        finally
        {
            Drop(characterId);
        }
    }

    public Character? UpdateCharacterEquipment(int accountId, int characterId, IReadOnlyList<ushort> equipmentIds)
    {
        Admit();
        using var request = Barrier(characterId);
        try
        {
            return _inner.UpdateCharacterEquipment(accountId, characterId, equipmentIds);
        }
        finally
        {
            Drop(characterId);
        }
    }

    public Character? UpdateHouseFurniture(int accountId, int characterId, IReadOnlyList<HouseFurnitureItem> items)
    {
        Admit();
        using var request = Barrier(characterId);
        try
        {
            return _inner.UpdateHouseFurniture(accountId, characterId, items);
        }
        finally
        {
            Drop(characterId);
        }
    }

    public Character? MarkFirstBattleCompleted(int accountId, int characterId)
    {
        try
        {
            return AfterBattle(() => _inner.MarkFirstBattleCompleted(accountId, characterId));
        }
        finally
        {
            Drop(characterId);
        }
    }

    public Character? CreateCharacter(int accountId, CharacterAppearance appearance, int maximumCharacters)
    {
        var created = _inner.CreateCharacter(accountId, appearance, maximumCharacters);
        if (created is not null)
            Drop(created.Id);
        return created;
    }

    public bool DeleteCharacter(int accountId, int characterId)
    {
        Admit();
        try
        {
            return _inner.DeleteCharacter(accountId, characterId);
        }
        finally
        {
            Drop(characterId);
        }
    }

    public AppearanceChangeResult ChangeAppearance(int accountId, int characterId, DateTimeOffset characterCreatedAt,
        AppearanceChange change, long legacyPointCost, bool saveForMakeUp)
    {
        Admit();
        using var request = Barrier(characterId);
        try
        {
            return _looks.ChangeAppearance(accountId, characterId, characterCreatedAt, change, legacyPointCost, saveForMakeUp);
        }
        finally
        {
            Drop(characterId);
        }
    }

    public ItemPurchaseResult PurchaseItems(int accountId, int characterId, DateTimeOffset characterCreatedAt,
        IReadOnlyList<ItemPurchaseLine> lines, int itemTypeCapacity)
    {
        using var request = Barrier(characterId);
        return Trade(nameof(PurchaseItems), characterId,
            () => _economy.PurchaseItems(accountId, characterId, characterCreatedAt, lines, itemTypeCapacity));
    }

    public ItemPurchaseResult PurchaseItemsWithLegacyPoints(int accountId, int characterId, DateTimeOffset characterCreatedAt,
        IReadOnlyList<ItemPurchaseLine> lines, int itemTypeCapacity)
    {
        using var request = Barrier(characterId);
        return Trade(nameof(PurchaseItemsWithLegacyPoints), characterId,
            () => _economy.PurchaseItemsWithLegacyPoints(accountId, characterId, characterCreatedAt, lines, itemTypeCapacity));
    }

    public ItemSaleResult SellItems(int accountId, int characterId, DateTimeOffset characterCreatedAt,
        IReadOnlyList<ItemSaleLine> lines)
    {
        using var request = Barrier(characterId);
        return Trade(nameof(SellItems), characterId, () => _economy.SellItems(accountId, characterId, characterCreatedAt, lines));
    }

    public bool TryCompleteHouseIntroduction(int accountId, int characterId, DateTimeOffset characterCreatedAt)
    {
        Admit();
        try
        {
            return _house.TryCompleteHouseIntroduction(accountId, characterId, characterCreatedAt);
        }
        finally
        {
            Drop(characterId);
        }
    }

    public bool TryCompleteRulerGreetingAndGrantWeapon(int accountId, int characterId, DateTimeOffset characterCreatedAt)
    {
        Admit();
        using var request = Barrier(characterId);
        try
        {
            return _outdoor.TryCompleteRulerGreetingAndGrantWeapon(accountId, characterId, characterCreatedAt);
        }
        finally
        {
            Drop(characterId);
        }
    }

    public Character? EquipArsenalWeapon(int accountId, int characterId, ushort catalogId, byte catalogRank)
    {
        Admit();
        using var request = Barrier(characterId);
        try
        {
            return _arsenal.EquipArsenalWeapon(accountId, characterId, catalogId, catalogRank);
        }
        finally
        {
            Drop(characterId);
        }
    }

    public IReadOnlyList<string> ReleaseArsenalCopies(Func<Character, ushort, bool> keeps)
    {
        try
        {
            return AtStart(() => _arsenal.ReleaseArsenalCopies(keeps));
        }
        finally
        {
            if (_records is not null)
            {
                _records.BumpAll();
                _metrics.Evicted(_records.Count);
            }
        }
    }

    public WeaponServiceResult ApplyWeaponService(int accountId, int characterId, DateTimeOffset characterCreatedAt,
        WeaponInstance expected, WeaponInstance updated, WeaponServiceCharge charge)
    {
        Admit();
        using var request = Barrier(characterId);
        try
        {
            return Trade(nameof(ApplyWeaponService), characterId,
                () => _service.ApplyWeaponService(accountId, characterId, characterCreatedAt, expected, updated, charge));
        }
        finally
        {
            Drop(characterId);
        }
    }

    public IReadOnlyList<WeaponWearResult> WearWeapons(IReadOnlyList<WeaponWearEntry> entries, Func<int, int> roll)
    {
        try
        {
            return AfterBattle(() => _wear.WearWeapons(entries, roll));
        }
        finally
        {
            if (entries is not null)
                foreach (var characterId in entries.Where(entry => entry is not null).Select(entry => entry.CharacterId).Distinct())
                    Drop(characterId);
        }
    }

    public bool RecordArenaMatch(ArenaMatchReceipt receipt)
    {
        try
        {
            return AfterBattle(() => _arena.RecordArenaMatch(receipt));
        }
        finally
        {
            if (receipt?.Participants is { } participants)
                foreach (var characterId in participants.Where(item => item is not null).Select(item => item.CharacterId).Distinct())
                    Drop(characterId);
        }
    }

    public bool RecordCampaignBattle(int accountId, int characterId, long battleKey, bool victory, bool defeat,
        int knockouts, int basesCaptured, int officersDefeated, int flaskUpgrades, int honor, TimeSpan elapsed)
    {
        // Under journal: keyed, committed or journaled before its 64:02 (PersistenceGateway.Campaign.cs).
        if (_journal is not null)
            return RecordCampaignKeyed(new CampaignBattleEntry(accountId, characterId, battleKey, victory, defeat, knockouts,
                basesCaptured, officersDefeated, flaskUpgrades, honor, elapsed, CampaignProcess));
        try
        {
            return AfterBattle(() => _campaign.RecordCampaignBattle(accountId, characterId, battleKey, victory, defeat, knockouts,
                basesCaptured, officersDefeated, flaskUpgrades, honor, elapsed));
        }
        finally
        {
            Drop(characterId);
        }
    }

    /// <summary>Raises the character's version in the read model, if it holds a slot for it.</summary>
    private void Drop(int characterId)
    {
        if (_records is null)
            return;
        _records.Bump(characterId);
        _metrics.Evicted();
    }
}
