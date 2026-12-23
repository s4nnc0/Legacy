using Legacy.Server.Domain;
using Legacy.Server.Persistence.Gateway;

namespace Legacy.Server.Persistence;

public enum SpoilsOutcome
{
    /// <summary>The record was settled: its spoils given as decided, the record marked reported, one save.</summary>
    Settled,

    /// <summary>No record of the key waits (none, or reported already): nothing changed.</summary>
    NotPending,

    UnknownCharacter,
}

/// <summary>What the House report's C2S 035F gives for one record, decided over the stored state under the storage's lock.</summary>
public sealed record SpoilsGrant(IReadOnlyList<OldCoinStack> Coins, IReadOnlyList<ItemStack> Items, string Text)
{
    /// <summary>The weapon copies the Armory discards remove (instance ids; never the equipped one).</summary>
    public IReadOnlyList<int> RemovedWeapons { get; init; } = [];

    /// <summary>The weapon copies the Acquire choices add (their instance ids given by the storage).</summary>
    public IReadOnlyList<WeaponInstance> AddedWeapons { get; init; } = [];

    /// <summary>
    /// The owned gear after the gear's Acquire and Wardrobe discards (<see cref="Game.Scenario.RetailWardrobe.Decide"/>); null: unchanged.
    /// </summary>
    public IReadOnlyList<OwnedGearPiece>? OwnedGear { get; init; }
}

/// <summary>The outcome, the record and the items after it (as they are when nothing changed), and the grant that was given.</summary>
public sealed record SpoilsResult(SpoilsOutcome Outcome, CharacterProgress? Progress, CharacterEconomy? Economy, SpoilsGrant? Grant);

/// <summary>The House report of a quest battle's record (<see cref="CharacterProgress.QuestBattles"/>).</summary>
public interface ISpoilsRepository
{
    SpoilsResult TrySettle(CharacterProgressIdentity identity, string key,
        Func<QuestBattleRecord, CharacterProgress, CharacterEconomy, Character, SpoilsGrant> decide);

    SpoilsResult TrySettleItems(CharacterProgressIdentity identity, string key, Func<CharacterProgress, CharacterEconomy, SpoilsGrant> decide);

    /// <summary>
    /// The House Wardrobe's action under retail (task 144's C2S 0A03): the five worn ids (Head, Torso, Arms, Legs, Cape) saved with the
    /// owned gear in one save.
    /// </summary>
    Character? TryWearOwned(CharacterProgressIdentity identity, IReadOnlyList<ushort> equipmentIds);
}

/// <summary>Where the spoils of a storage's quest records are settled (<see cref="ISpoilsRepository"/>); null when it keeps none.</summary>
public static class SpoilsStore
{
    public static ISpoilsRepository? Of(IGameRepository repository) => repository switch
    {
        PersistenceGateway gateway => gateway.Spoils,
        JsonGameRepository json => json.Spoils,
        _ => null,
    };
}
