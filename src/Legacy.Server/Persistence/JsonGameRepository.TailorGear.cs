using Legacy.Server.Domain;
using Legacy.Server.Game;

namespace Legacy.Server.Persistence;

public sealed partial class JsonGameRepository
{
    internal ushort[][] ReadTailorGear(CharacterProgressIdentity identity, ClientGearCatalog catalog)
    {
        lock (_gate)
        {
            var index = CharacterIndexOf(identity);
            if (index < 0) throw new InvalidDataException("Tailor gear: character identity changed.");
            var character = _state.Characters[index];
            return TailorGearStore.Collect(character, ProgressOf(identity)?.OwnedGear, catalog);
        }
    }

    internal TailorGearStore.Result BuyTailorGear(CharacterProgressIdentity identity, ushort id, ClientGearCatalog catalog)
    {
        lock (_gate)
        {
            RequireSupportedEconomyRevision();
            var index = CharacterIndexOf(identity);
            if (index < 0) return new(TailorGearStore.Outcome.UnknownCharacter, null);
            var character = _state.Characters[index];
            var economy = EconomyOf(character);
            var part = id / 10_000;
            if (id == 0 || part >= ClientGearCatalog.GroupCount ||
                !catalog.IsWearable(id, (ClientGearCategory)part, character.Gender) ||
                !GearCloset.StatusAllowed(id))
                return new(TailorGearStore.Outcome.InvalidGear, economy);

            var progress = ProgressOf(identity) is { } stored ? ProgressCopy(stored) : Domain.CharacterProgress.Starting(identity);
            var groups = TailorGearStore.Collect(character, progress.OwnedGear, catalog);
            if (groups[part].Contains(id))
                return new(TailorGearStore.Outcome.AlreadyOwned, economy);
            if (groups[part].Length >= GearSlots.Capacity)
                return new(TailorGearStore.Outcome.Full, economy);
            if (economy.Gold < TailorGearPreview.Price)
                return new(TailorGearStore.Outcome.InsufficientGold, economy);

            var owned = (progress.OwnedGear ?? []).Where(piece => piece is not null).ToList();
            for (var group = 0; group < groups.Length; group++)
                foreach (var piece in groups[group])
                    if (!owned.Any(item => item.Part == group && item.CatalogId == piece))
                        owned.Add(new OwnedGearPiece((byte)group, piece));
            owned.Add(new OwnedGearPiece((byte)part, id));
            if (!IsValidOwnedGear(owned)) return new(TailorGearStore.Outcome.InvalidGear, economy);

            var record = new CharacterEconomyRecord(identity.AccountId, identity.CharacterId, identity.CharacterCreatedAt,
                economy.Gold - TailorGearPreview.Price,
                economy.Items.Select(item => new ItemStackRecord(item.ItemId, item.Quantity)).ToList(), economy.LegacyPoints);
            var oldProgress = _state.CharacterProgress;
            var oldEconomies = _state.CharacterEconomies;
            var oldRevision = _state.EconomyRevision;
            try
            {
                _state.CharacterProgress = WithProgress(progress with { OwnedGear = owned.AsReadOnly() });
                _state.CharacterEconomies = (oldEconomies ?? []).Where(item => item is not null &&
                    (item.AccountId != identity.AccountId || item.CharacterId != identity.CharacterId)).Append(record).ToList();
                _state.EconomyRevision = CurrentEconomyRevision;
                Save();
            }
            catch
            {
                _state.CharacterProgress = oldProgress;
                _state.CharacterEconomies = oldEconomies;
                _state.EconomyRevision = oldRevision;
                throw;
            }
            // Same unlimited-wallet policy as the weapon shop.
            return new(TailorGearStore.Outcome.Bought, EconomyOf(character));
        }
    }
}
