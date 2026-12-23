using System.Text;
using Legacy.Server.Domain;

namespace Legacy.Server.Persistence;

/// <summary>The JSON save's side of the battle-result journal (<see cref="IResultJournalStorage"/>).</summary>
public sealed partial class JsonGameRepository : IResultJournalStorage
{
    private sealed partial class State
    {
        // Written only once a key is kept: a save that never had the keys stays byte for byte what it was.
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public List<AppliedResult>? AppliedResults { get; set; }
    }

    /// <summary>One result applied while the keys were on.</summary>
    private sealed record AppliedResult(Guid ResultId, BattleResultKind Kind, DateTimeOffset AppliedAt);

    private volatile bool _keyed;

    // Under _gate: the ids of the kept keys, for the list they were read from (a new list, as after a prune, reads them again).
    private HashSet<Guid>? _appliedIds;
    private List<AppliedResult>? _appliedIdsOf;

    /// <summary>The keys a save keeps at most beyond a journal's longest wait.</summary>
    internal int AppliedLimit { get; set; } = 100_000;

    /// <summary>The time a key is kept with and pruned against.</summary>
    internal Func<DateTimeOffset> AppliedClock { get; set; } = static () => DateTimeOffset.UtcNow;

    /// <summary>The ids of the results the save keeps as applied.</summary>
    internal IReadOnlyList<Guid> AppliedResultIds
    {
        get
        {
            lock (_gate)
                return [.. (_state.AppliedResults ?? []).Select(item => item.ResultId)];
        }
    }

    string IResultJournalStorage.JournalName => $"JSON {_path}";

    bool IResultJournalStorage.KeyedResults
    {
        get => _keyed;
        set => _keyed = value;
    }

    Guid? IResultJournalStorage.JournalIdentity(bool create)
    {
        var path = _path + ".identity";
        if (File.Exists(path))
        {
            var text = File.ReadAllText(path).Trim();
            return Guid.TryParseExact(text, "D", out var identity) && identity != Guid.Empty
                ? identity
                : throw new InvalidDataException($"The journal identity file '{path}' does not hold one GUID.");
        }
        if (!create)
            return null;
        var made = Guid.NewGuid();
        var temporary = path + ".new";
        using (var file = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            file.Write(Encoding.ASCII.GetBytes(made.ToString("D") + "\n"));
            file.Flush(flushToDisk: true);
        }
        File.Move(temporary, path, overwrite: false);
        return made;
    }

    int IResultJournalStorage.PruneAppliedResults(TimeSpan keep)
    {
        lock (_gate)
        {
            var previous = _state.AppliedResults;
            if (previous is null)
                return 0;
            var cut = AppliedClock() - keep;
            var kept = previous.Where(item => item is not null && item.AppliedAt >= cut).ToList();
            var removed = previous.Count - kept.Count;
            if (removed == 0)
                return 0;
            try
            {
                _state.AppliedResults = kept;
                Save();
            }
            catch
            {
                _state.AppliedResults = previous;
                throw;
            }
            return removed;
        }
    }

    /// <summary>A result under the keys.</summary>
    private BattleResultOutcome ApplyKeyed(BattleResult result, Func<int, int> roll)
    {
        var (receipt, campaign) = BattleResults.KeyedOf(result, roll);
        lock (_gate)
        {
            var kept = AppliedIdsLocked();
            if (kept.Contains(result.ResultId))
                return new BattleResultOutcome(false, []);
            var previousApplied = _state.AppliedResults;
            List<AppliedResult>? added = null;
            var previousRecords = _state.ArenaRecords;
            var previousReceipts = _state.ArenaReceipts;
            var previousCampaign = _state.CampaignRecords;
            var previousProgress = _state.CharacterProgress;
            var (previousEconomies, previousEconomyRevision) = (_state.CharacterEconomies, _state.EconomyRevision);
            SpiritGrant? spirit = null;
            var previousCharacters = new Dictionary<int, Character>();
            try
            {
                List<WeaponWearResult> wear = [];
                if (receipt is not null)
                {
                    if (!RecordArenaMatchLocked(receipt))
                        return new BattleResultOutcome(false, []);
                    wear = WearWeaponsLocked(result.Wear, roll, previousCharacters);
                }
                else if (!RecordCampaignLocked(campaign!, out spirit))
                    return new BattleResultOutcome(false, []);
                added = _state.AppliedResults ??= [];
                added.Add(new AppliedResult(result.ResultId, result.Kind, AppliedClock()));
                Save();
                kept.Add(result.ResultId);
                _appliedIdsOf = added;
                TrimAppliedLocked(added, kept);
                return new BattleResultOutcome(true, wear.AsReadOnly()) { Spirit = spirit };
            }
            catch
            {
                if (added is { Count: > 0 })
                    added.RemoveAt(added.Count - 1);
                _state.AppliedResults = previousApplied;
                _state.ArenaRecords = previousRecords;
                _state.ArenaReceipts = previousReceipts;
                _state.CampaignRecords = previousCampaign;
                _state.CharacterProgress = previousProgress;
                (_state.CharacterEconomies, _state.EconomyRevision) = (previousEconomies, previousEconomyRevision);
                foreach (var (index, character) in previousCharacters)
                    _state.Characters[index] = character;
                throw;
            }
        }
    }

    /// <summary>Under <c>_gate</c>: the ids of the kept keys.</summary>
    private HashSet<Guid> AppliedIdsLocked()
    {
        var list = _state.AppliedResults;
        if (_appliedIds is null || !ReferenceEquals(_appliedIdsOf, list))
        {
            _appliedIds = [.. (list ?? []).Where(item => item is not null).Select(item => item.ResultId)];
            _appliedIdsOf = list;
        }
        return _appliedIds;
    }

    /// <summary>Under <c>_gate</c>, after a save, in memory only (the next save writes it).</summary>
    private void TrimAppliedLocked(List<AppliedResult> list, HashSet<Guid> kept)
    {
        var limit = Math.Max(0, AppliedLimit);
        if (list.Count <= limit + Math.Max(1, limit / 64))
            return;
        var floor = AppliedClock() - Gateway.ResultJournal.MaximumAge;
        var cut = 0;
        while (cut < list.Count - limit && (list[cut] is null || list[cut].AppliedAt < floor))
            cut++;
        if (cut == 0)
            return;
        foreach (var item in list.Take(cut))
            if (item is not null)
                kept.Remove(item.ResultId);
        list.RemoveRange(0, cut);
    }

    /// <summary>Under <c>_gate</c>, without saving.</summary>
    private bool RecordCampaignLocked(CampaignBattleEntry entry, out SpiritGrant? spirit)
    {
        spirit = null;
        var character = _state.Characters.FirstOrDefault(item => item.AccountId == entry.AccountId && item.Id == entry.CharacterId);
        if (character is null)
            return false;
        var records = (_state.CampaignRecords ?? []).Where(item => item is not null).ToList();
        var current = records.FirstOrDefault(item => item.AccountId == entry.AccountId && item.CharacterId == entry.CharacterId &&
                          item.CharacterCreatedAt == character.CreatedAt) ??
                      new CampaignRecord(entry.AccountId, entry.CharacterId, character.CreatedAt, 0, 0, 0, 0, 0, 0, 0, 0, 0, long.MinValue);
        var updated = current with
        {
            Sorties = current.Sorties + 1,
            Victories = current.Victories + (entry.Victory ? 1 : 0),
            Defeats = current.Defeats + (entry.Defeat ? 1 : 0),
            Knockouts = current.Knockouts + entry.Knockouts,
            BasesCaptured = current.BasesCaptured + entry.BasesCaptured,
            OfficersDefeated = current.OfficersDefeated + entry.OfficersDefeated,
            FlaskUpgrades = current.FlaskUpgrades + entry.FlaskUpgrades,
            Honor = current.Honor + entry.Honor,
            PlaySeconds = current.PlaySeconds + (int)Math.Max(0, entry.Elapsed.TotalSeconds),
            LastBattleKey = entry.BattleKey,
        };
        records.RemoveAll(item => item.AccountId == entry.AccountId && item.CharacterId == entry.CharacterId);
        records.Add(updated);
        _state.CampaignRecords = records;
        // testing.spirits campaign: the Spirit under the same key and in the same save (JsonGameRepository.CampaignSpirit.cs).
        if (entry.Spirit != 0) spirit = GrantSpiritLocked(character, entry.Spirit);
        return true;
    }
}
