using Legacy.Server.Battle;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Game;

/// <summary>
/// Who of a finished Arena/Confront match is still on its Results, for the lit numbers of <see cref="ArenaResultsProtocol"/>.
/// </summary>
public static class ArenaResultsPresence
{
    private sealed class Board(DateTimeOffset opened)
    {
        public DateTimeOffset Opened { get; } = opened;
        public HashSet<int> Expected { get; } = [];
        public HashSet<int> Gone { get; } = [];
        public Dictionary<int, (long Connection, ArenaBattleResult Result)> Present { get; } = [];
    }

    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    private static readonly object Gate = new();
    private static readonly Dictionary<Guid, Board> Boards = [];
    private static readonly Dictionary<long, (Guid Match, int Character)> Connections = [];

    /// <summary>Hook: the clock of the board lifetime.</summary>
    public static Func<DateTimeOffset> Clock { get; set; } = () => DateTimeOffset.UtcNow;

    /// <summary>Hook: sends 78:02 to a Game connection.</summary>
    public static Func<long, IReadOnlyList<byte[]>, bool> Push { get; set; } =
        (connection, packets) => ScenePresence.TryPush(connection, packets, null);

    /// <summary>How long an expected player may take to reach its Results (the one-minute return lease and a margin).</summary>
    public static TimeSpan JoinWindow { get; set; } = TimeSpan.FromSeconds(75);

    /// <summary>When a departure's 78:02 is sent the second time.</summary>
    public static TimeSpan RepeatDelay { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>The match end armed this player's Results return.</summary>
    public static void Expect(ArenaBattleResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        lock (Gate)
        {
            PruneLocked();
            BoardLocked(result.MatchId).Expected.Add(result.CharacterId);
        }
        Schedule(JoinWindow, () => Abandon(result.MatchId, result.CharacterId));
    }

    /// <summary>The match end armed this player's Results return with a lease longer than the one-minute lease of a battle here.</summary>
    public static void Expect(ArenaBattleResult result, TimeSpan window)
    {
        ArgumentNullException.ThrowIfNull(result);
        lock (Gate)
        {
            PruneLocked();
            BoardLocked(result.MatchId).Expected.Add(result.CharacterId);
        }
        Schedule(window, () => Abandon(result.MatchId, result.CharacterId));
    }

    /// <summary>The player's Game connection took its Results.</summary>
    public static void Join(GameSessionContext session, ArenaBattleResult result)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(result);
        lock (Gate)
        {
            PruneLocked();
            var board = BoardLocked(result.MatchId);
            if (board.Gone.Contains(result.CharacterId))
                return;
            board.Expected.Add(result.CharacterId);
            board.Present[result.CharacterId] = (session.ConnectionId, result);
            Connections[session.ConnectionId] = (result.MatchId, result.CharacterId);
        }
    }

    /// <summary>True while the character of the match is expected at or present on its Results.</summary>
    public static bool IsLit(Guid match, int characterId)
    {
        lock (Gate)
            return Boards.TryGetValue(match, out var board) && board.Expected.Contains(characterId) && !board.Gone.Contains(characterId);
    }

    /// <summary>The connection's player left its Results (Quit or a closed connection); nothing when it has none.</summary>
    public static void Leave(long connectionId)
    {
        Guid match;
        int character;
        List<(long Connection, ArenaBattleResult Result)> others;
        lock (Gate)
        {
            if (!Connections.Remove(connectionId, out var entry) || !Boards.TryGetValue(entry.Match, out var board))
                return;
            (match, character) = entry;
            board.Present.Remove(character);
            others = GoneLocked(board, match, character);
        }
        Tell(match, character, others, $"Game[{connectionId}] left the Results");
    }

    /// <summary>An expected player that has not reached its Results by now is gone.</summary>
    internal static void Abandon(Guid match, int character)
    {
        List<(long Connection, ArenaBattleResult Result)> others;
        lock (Gate)
        {
            if (!Boards.TryGetValue(match, out var board) || !board.Expected.Contains(character) ||
                board.Present.ContainsKey(character) || board.Gone.Contains(character))
                return;
            others = GoneLocked(board, match, character);
        }
        Tell(match, character, others, $"character {character} never reached the Results");
    }

    /// <summary>Hook: forgets every board.</summary>
    public static void Reset()
    {
        lock (Gate)
        {
            Boards.Clear();
            Connections.Clear();
        }
    }

    private static List<(long Connection, ArenaBattleResult Result)> GoneLocked(Board board, Guid match, int character)
    {
        board.Gone.Add(character);
        var others = board.Present.Values.ToList();
        if (board.Expected.IsSubsetOf(board.Gone))
            Boards.Remove(match);
        return others;
    }

    /// <summary>78:02 to every other present player at the row its own 13:02 drew the departed player in, then once more.</summary>
    private static void Tell(Guid match, int character, List<(long Connection, ArenaBattleResult Result)> others, string what)
    {
        var told = new List<(long Connection, byte[] Packet)>();
        foreach (var (connection, result) in others)
        {
            if (!ArenaResultsProtocol.TrySlotOf(result, character, out var section, out var row))
                continue;
            var packet = ArenaResultsProtocol.BuildPresencePush(section, row);
            if (Push(connection, [packet]))
                told.Add((connection, packet));
        }
        ConsoleLog.Info($"{what} of match {match}: character {character}'s number turns grey for {told.Count} of " +
            $"{others.Count} player(s) still there.");
        if (told.Count > 0)
            Schedule(RepeatDelay, () => Repeat(match, told));
    }

    private static void Repeat(Guid match, List<(long Connection, byte[] Packet)> told)
    {
        List<(long Connection, byte[] Packet)> still;
        lock (Gate)
            still = told.Where(item => Connections.TryGetValue(item.Connection, out var entry) && entry.Match == match).ToList();
        foreach (var (connection, packet) in still)
            Push(connection, [packet]);
    }

    private static void Schedule(TimeSpan delay, Action action)
    {
        if (delay <= TimeSpan.Zero || delay == Timeout.InfiniteTimeSpan)
            return;
        _ = Task.Delay(delay).ContinueWith(_ =>
        {
            try
            {
                action();
            }
            catch (Exception exception)
            {
                ConsoleLog.Warning($"Game: a Results presence timer failed: {exception.Message}");
            }
        }, TaskScheduler.Default);
    }

    private static Board BoardLocked(Guid match)
    {
        if (!Boards.TryGetValue(match, out var board))
            Boards[match] = board = new Board(Clock());
        return board;
    }

    private static void PruneLocked()
    {
        var limit = Clock() - Lifetime;
        var expired = Boards.Where(item => item.Value.Opened < limit).Select(item => item.Key).ToHashSet();
        if (expired.Count == 0)
            return;
        foreach (var match in expired)
            Boards.Remove(match);
        foreach (var connection in Connections.Where(item => expired.Contains(item.Value.Match)).Select(item => item.Key).ToArray())
            Connections.Remove(connection);
    }
}
