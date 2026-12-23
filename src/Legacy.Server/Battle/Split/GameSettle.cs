using System.Diagnostics;
using System.Globalization;
using Legacy.Server.Diagnostics;
using Legacy.Server.Persistence;

namespace Legacy.Server.Battle.Split;

/// <summary>
/// The settle of a launch under battleProcess: separate: the launch freezes its players' loadouts after the results of their earlier
/// battles are in the storage.
/// </summary>
internal sealed class GameSettle
{
    private readonly object _gate = new();
    private readonly Dictionary<int, int> _arrived = [];
    private readonly Dictionary<Guid, int[]> _running = [];
    private long _staleServed;

    /// <summary>Launches that read a loadout before a result of the Battle process reached the storage.</summary>
    public long StaleServed => Interlocked.Read(ref _staleServed);

    internal object Gate => _gate;

    /// <summary>A remote match was created: until its result arrives (or it is closed or lost) its players' result is out there.</summary>
    public void RemoteStarted(Guid match, int[] characters)
    {
        lock (_gate)
            _running[match] = characters;
    }

    /// <summary>The match's MatchFinished arrived (or the match is closed or lost).</summary>
    public void ResultReceived(Guid match)
    {
        lock (_gate)
            _running.Remove(match);
    }

    /// <summary>The reader took a result of these characters; the results thread has not handed it to the storage yet.</summary>
    public void Arrived(IReadOnlyCollection<int> characters)
    {
        lock (_gate)
            foreach (var character in characters)
                _arrived[character] = _arrived.GetValueOrDefault(character) + 1;
    }

    /// <summary>The result was handed to the storage (or refused before it): a launch waiting for it goes on.</summary>
    public void HandedOver(IReadOnlyCollection<int> characters)
    {
        lock (_gate)
        {
            foreach (var character in characters)
            {
                var left = _arrived.GetValueOrDefault(character) - 1;
                if (left > 0)
                    _arrived[character] = left;
                else
                    _arrived.Remove(character);
            }
            Monitor.PulseAll(_gate);
        }
    }

    /// <summary>Results of <paramref name="character"/> arrived and not handed over yet.</summary>
    public int ArrivedOf(int character)
    {
        lock (_gate)
            return _arrived.GetValueOrDefault(character);
    }

    public int Running
    {
        get { lock (_gate) return _running.Count; }
    }

    public bool Settle(IBattleResultGateway? gateway, IReadOnlyCollection<int> characters, TimeSpan budget)
    {
        ArgumentNullException.ThrowIfNull(characters);
        var started = Stopwatch.GetTimestamp();
        List<(int Character, Guid Match)> running = [];
        int? late = null;
        lock (_gate)
        {
            foreach (var (match, players) in _running)
                foreach (var character in players)
                    if (characters.Contains(character))
                        running.Add((character, match));
            foreach (var character in characters)
            {
                while (late is null && _arrived.GetValueOrDefault(character) > 0)
                {
                    var left = budget - Stopwatch.GetElapsedTime(started);
                    if (left <= TimeSpan.Zero)
                        late = character;
                    else
                        Monitor.Wait(_gate, left);
                }
                if (late is not null)
                    break;
            }
        }
        foreach (var (character, match) in running)
        {
            var stale = Interlocked.Increment(ref _staleServed);
            ConsoleLog.Warning(string.Create(CultureInfo.InvariantCulture,
                $"Storage: a launch reads the last committed loadout of character {character}: its match {match} in the Battle " +
                $"process has sent no result yet (still running, or the result is still in the Battle process; stale served {stale})."));
        }
        if (late is { } waited)
        {
            var stale = Interlocked.Increment(ref _staleServed);
            ConsoleLog.Warning(string.Create(CultureInfo.InvariantCulture,
                $"Storage: a launch reads the last committed loadout of character {waited}: a result of the Battle process arrived " +
                $"and is not handed to the storage after {budget.TotalSeconds:0.#} s (stale served {stale})."));
            return false;
        }
        var rest = budget - Stopwatch.GetElapsedTime(started);
        return (gateway?.Settle(characters, rest > TimeSpan.Zero ? rest : TimeSpan.Zero) ?? true) && running.Count == 0;
    }
}
