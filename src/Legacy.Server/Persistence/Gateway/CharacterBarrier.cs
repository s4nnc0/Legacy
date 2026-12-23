using System.Collections.Concurrent;

namespace Legacy.Server.Persistence.Gateway;

/// <summary>
/// The characters with a battle result in the queue that the storage does not hold yet: for each such character its results in the order
/// they were handed over.
/// </summary>
internal sealed class CharacterBarrier
{
    private sealed class Slot
    {
        public List<PendingResult> Items { get; } = new(2);

        /// <summary>Removed from the map: an add that finds it takes a new slot.</summary>
        public bool Dead { get; set; }
    }

    private readonly ConcurrentDictionary<int, Slot> _slots = new();

    /// <summary>The characters with a result the storage does not hold yet.</summary>
    public int Characters => _slots.Count;

    /// <summary>Whether <paramref name="characterId"/> has a result the storage does not hold yet (one map read).</summary>
    public bool Holds(int characterId) => _slots.ContainsKey(characterId);

    public void Add(PendingResult pending)
    {
        foreach (var characterId in pending.Characters)
        {
            while (true)
            {
                var slot = _slots.GetOrAdd(characterId, static _ => new Slot());
                lock (slot)
                {
                    if (slot.Dead)
                        continue;
                    slot.Items.Add(pending);
                    break;
                }
            }
        }
    }

    public void Remove(PendingResult pending)
    {
        foreach (var characterId in pending.Characters)
        {
            if (!_slots.TryGetValue(characterId, out var slot))
                continue;
            lock (slot)
            {
                if (!slot.Items.Remove(pending) || slot.Items.Count > 0 || slot.Dead)
                    continue;
                slot.Dead = true;
                _slots.TryRemove(new KeyValuePair<int, Slot>(characterId, slot));
            }
        }
    }

    /// <summary>The results of <paramref name="characterId"/> the storage does not hold yet, oldest first.</summary>
    public PendingResult[] Of(int characterId)
    {
        if (!_slots.TryGetValue(characterId, out var slot))
            return [];
        lock (slot)
            return [.. slot.Items];
    }
}
