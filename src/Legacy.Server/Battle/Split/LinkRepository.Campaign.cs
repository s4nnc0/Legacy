using Legacy.Server.Domain;
using Legacy.Server.Persistence;

namespace Legacy.Server.Battle.Split;

/// <summary>The Campaign side of the Battle process's storage that is none.</summary>
public sealed partial class LinkRepository : ICampaignRecordRepository
{
    private Func<int, int, Character?>? _soloSnapshot;
    private BattlePveLink? _solos;

    /// <summary>Where <see cref="GetCharacter"/> finds a Campaign battle's character, and where its end goes (set once).</summary>
    internal void UseSolos(Func<int, int, Character?> snapshot, BattlePveLink solos)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(solos);
        if (Interlocked.CompareExchange(ref _solos, solos, null) is not null)
            throw new InvalidOperationException("The Campaign link of this storage is set once.");
        _soloSnapshot = snapshot;
    }

    /// <summary>A character of a Campaign battle of this process, or null.</summary>
    private Character? SoloSnapshot(int accountId, int characterId) => _soloSnapshot?.Invoke(accountId, characterId);

    public CampaignRecord? GetCampaignRecord(int accountId, int characterId) => throw Refused(nameof(GetCampaignRecord));

    /// <summary>The Spirit crosses in the result the end armed (<see cref="CampaignBattleResult.Spirit"/>, LinkPveMap.RewardOf).</summary>
    public bool RecordCampaignBattle(int accountId, int characterId, long battleKey, bool victory, bool defeat, int knockouts,
        int basesCaptured, int officersDefeated, int flaskUpgrades, int honor, TimeSpan elapsed, ushort spirit) =>
        RecordCampaignBattle(accountId, characterId, battleKey, victory, defeat, knockouts, basesCaptured, officersDefeated, flaskUpgrades,
            honor, elapsed);

    public bool RecordCampaignBattle(int accountId, int characterId, long battleKey, bool victory, bool defeat, int knockouts,
        int basesCaptured, int officersDefeated, int flaskUpgrades, int honor, TimeSpan elapsed)
    {
        if (Volatile.Read(ref _solos) is not { } solos)
        {
            Interlocked.Increment(ref _calls);
            Interlocked.Increment(ref _mine);
            throw new IOException($"The Battle process has no Campaign link: the end of battle {battleKey} is not kept.");
        }
        try
        {
            return solos.Record(accountId, characterId, battleKey);
        }
        catch (IOException)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            throw new IOException($"The end of battle {battleKey} could not be handed to the link.", exception);
        }
    }
}
