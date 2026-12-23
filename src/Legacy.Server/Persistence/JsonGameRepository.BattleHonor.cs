using Legacy.Server.Domain;

namespace Legacy.Server.Persistence;

/// <summary>
/// The Honor of a finished PvP battle in the character's progress record under testing.battleRewards retail
/// (<see cref="Battle.BattleReward"/>).
/// </summary>
public sealed partial class JsonGameRepository
{
    /// <summary>How many times the state was written (each <see cref="Save"/>).</summary>
    internal int SavesHook { get; private set; }

    /// <summary>
    /// Under <c>_gate</c>, without saving: each participant's Honor above 0 added to its character's progress record, saturated at
    /// <see cref="uint.MaxValue"/>.
    /// </summary>
    private void AddBattleHonorLocked(ArenaMatchReceipt receipt)
    {
        foreach (var participant in receipt.Participants)
        {
            if (participant.Honor <= 0)
                continue;
            var character = _state.Characters.FirstOrDefault(item =>
                item.AccountId == participant.AccountId && item.Id == participant.CharacterId);
            if (character is null)
                continue;
            var identity = CharacterProgressIdentity.Of(character);
            var progress = ProgressOf(identity) is { } stored ? ProgressCopy(stored) : Domain.CharacterProgress.Starting(identity);
            var honor = (uint)Math.Min((ulong)progress.Honor + (ulong)participant.Honor, uint.MaxValue);
            _state.CharacterProgress = WithProgress(progress with { Honor = honor });
        }
    }
}
