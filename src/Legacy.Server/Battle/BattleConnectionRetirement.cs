using System.Collections.Concurrent;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

/// <summary>Closes a character's finished battle connection once the client is back on the Game server.</summary>
public static class BattleConnectionRetirement
{
    public static readonly TimeSpan ReturnGrace = TimeSpan.FromSeconds(1);

    private sealed record Entry(long ConnectionId, Action Close);

    private static readonly ConcurrentDictionary<int, Entry> Connections = new();

    private sealed class Registration(int characterId, Entry entry) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                ((ICollection<KeyValuePair<int, Entry>>)Connections)
                    .Remove(new KeyValuePair<int, Entry>(characterId, entry));
        }
    }

    /// <summary>Registers the battle connection a character is using; dispose when it ends.</summary>
    public static IDisposable Register(int characterId, long connectionId, Action close)
    {
        if (characterId <= 0) throw new ArgumentOutOfRangeException(nameof(characterId));
        ArgumentNullException.ThrowIfNull(close);
        var entry = new Entry(connectionId, close);
        Connections[characterId] = entry;
        return new Registration(characterId, entry);
    }

    /// <summary>Closes the character's battle connection after <paramref name="delay"/>.</summary>
    public static bool Retire(int characterId, TimeSpan delay)
    {
        if (!Connections.TryRemove(characterId, out var entry))
            return false;
        _ = RetireAsync(characterId, entry, delay);
        return true;
    }

    private static async Task RetireAsync(int characterId, Entry entry, TimeSpan delay)
    {
        if (delay > TimeSpan.Zero)
            await Task.Delay(delay).ConfigureAwait(false);
        ConsoleLog.Info($"Battle[{entry.ConnectionId}] closed after character {characterId} " +
            "returned to the Game server.");
        entry.Close();
    }

    internal static void Reset() => Connections.Clear();
}
