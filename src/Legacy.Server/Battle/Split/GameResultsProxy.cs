namespace Legacy.Server.Battle.Split;

/// <summary>The town's stand-in for a Battle connection of the Battle process (<see cref="BattleConnectionRetirement"/>).</summary>
internal sealed class GameResultsProxy
{
    public static readonly TimeSpan Life = TimeSpan.FromMinutes(10);

    private readonly object _gate = new();
    private readonly Dictionary<Guid, (long At, List<IDisposable> Registrations)> _byMatch = [];

    /// <summary>Matches with stand-ins now.</summary>
    public int Matches
    {
        get { lock (_gate) return _byMatch.Count; }
    }

    /// <summary>The stand-in of one armed seat; <paramref name="returned"/> runs when the character's Results login closes it.</summary>
    public void Register(Guid match, int characterId, Action returned)
    {
        ArgumentNullException.ThrowIfNull(returned);
        var registration = BattleConnectionRetirement.Register(characterId, 0, returned);
        List<IDisposable> old = [];
        lock (_gate)
        {
            var now = Environment.TickCount64;
            foreach (var (id, entry) in _byMatch)
                if (now - entry.At > (long)Life.TotalMilliseconds)
                    old.AddRange(entry.Registrations);
            if (old.Count > 0)
                foreach (var id in _byMatch.Where(item => now - item.Value.At > (long)Life.TotalMilliseconds).Select(item => item.Key).ToArray())
                    _byMatch.Remove(id);
            if (!_byMatch.TryGetValue(match, out var current))
                _byMatch[match] = current = (now, []);
            current.Registrations.Add(registration);
        }
        foreach (var stale in old)
            stale.Dispose();
    }

    /// <summary>Removes the match's stand-ins (a Results login after this closes nothing there).</summary>
    public int Close(Guid match)
    {
        List<IDisposable>? registrations = null;
        lock (_gate)
            if (_byMatch.Remove(match, out var entry))
                registrations = entry.Registrations;
        foreach (var registration in registrations ?? [])
            registration.Dispose();
        return registrations?.Count ?? 0;
    }

    public void Clear()
    {
        List<IDisposable> all;
        lock (_gate)
        {
            all = _byMatch.Values.SelectMany(entry => entry.Registrations).ToList();
            _byMatch.Clear();
        }
        foreach (var registration in all)
            registration.Dispose();
    }
}
