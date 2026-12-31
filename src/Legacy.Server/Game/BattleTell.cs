using System.Buffers.Binary;
using System.Collections.Concurrent;
using Legacy.Server.Battle;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Game;

/// <summary><see cref="BattleTellTestingRule"/>: a tell to a character that is away in a battle.</summary>
public static partial class BattleTell
{
    /// <summary>The characters marked as away at once; past it a tell to a further one is answered (kind 1).</summary>
    public const int MaxAway = 4096;

    /// <summary>The lines kept for one character; past it the teller gets 6A08 kind 2.</summary>
    public const int LinesPerCharacter = 8;

    /// <summary>The lines of one teller kept for one character; past it that teller gets 6A08 kind 2.</summary>
    public const int LinesPerTeller = 4;

    /// <summary>The lines kept in all; past it the teller gets 6A08 kind 2.</summary>
    public const int MaxHeld = 4096;

    /// <summary>How long a character counts as away without a login (<see cref="PartyRegistry.BattleGrace"/>).</summary>
    public static readonly TimeSpan LongestAway = PartyRegistry.BattleGrace;

    /// <summary>How long a line is kept.</summary>
    public static readonly TimeSpan LongestHeld = PartyRegistry.BattleGrace;

    /// <summary>How long the mark of a character that is back stays, so that a second retire of the same connection finds it.</summary>
    internal static readonly TimeSpan ReturnedKept = TimeSpan.FromSeconds(60);

    /// <summary>The least time between two passes over the marks and the kept lines.</summary>
    internal static readonly TimeSpan SweepEvery = TimeSpan.FromSeconds(60);

    private const int SyncLength = 10;

    /// <summary>A character whose Game connection was retired for a battle.</summary>
    private sealed class Mark(int accountId, int characterId, long sourceConnectionId, long since)
    {
        private long _returnedAt = -1;

        public int AccountId { get; } = accountId;
        public int CharacterId { get; } = characterId;
        public long SourceConnectionId { get; } = sourceConnectionId;
        public long Since { get; } = since;

        public bool Returned => Interlocked.Read(ref _returnedAt) >= 0;

        public void Return(long now) => Interlocked.CompareExchange(ref _returnedAt, Math.Max(0, now), -1);

        public bool Away(long now) => !Returned && now - Since < (long)LongestAway.TotalMilliseconds;

        public bool Spent(long now) => Interlocked.Read(ref _returnedAt) is >= 0 and var at
            ? now - at >= (long)ReturnedKept.TotalMilliseconds
            : now - Since >= (long)LongestAway.TotalMilliseconds;
    }

    /// <summary>One kept line: who wrote it, when, its 6A08 and, under live, what its battle shows of it.</summary>
    private readonly record struct Held(int TellerCharacterId, long At, byte[] Packet, BattleLine? Shown = null);

    /// <summary>The lines kept for one character; the lock is a leaf (no push, no line and no storage inside it).</summary>
    private sealed class Queue
    {
        public object Gate { get; } = new();
        public List<Held> Lines { get; } = [];
        public bool Closed { get; set; }
        public bool Delivering { get; set; }

        public BattleLine? InFlight { get; set; }
        public long InFlightFor { get; set; }
        public long InFlightAt { get; set; }

        /// <summary>Under live: something asked for the lines while they were on their way; they are looked at again.</summary>
        public bool Again { get; set; }
    }

    private static readonly ConcurrentDictionary<int, Mark> Marks = new();
    private static readonly ConcurrentDictionary<int, Queue> Queues = new();

    /// <summary>The lines of tells kept or refused: ten per ten seconds, the rest counted.</summary>
    internal static readonly FaultLineBudget Lines = new(10, TimeSpan.FromSeconds(10));

    /// <summary>The clock in milliseconds.</summary>
    internal static Func<long> Clock { get; set; } = static () => Environment.TickCount64;

    private static volatile BattleTellTestingRule _rule = BattleTellTestingRule.Off;
    private static int _marked;
    private static int _held;
    private static long _delivered;
    private static long _refused;
    private static long _expired;
    private static long _nextSweep = long.MinValue;

    /// <summary>The rule of every tell afterwards (testing.battleTell, set once at start in both roles).</summary>
    public static BattleTellTestingRule Rule => _rule;

    /// <summary>The test of the hooks: false under off.</summary>
    public static bool On => _rule != BattleTellTestingRule.Off;

    /// <summary>Whether a line is kept: hold, and live for what the battle cannot show yet.</summary>
    public static bool Holds => _rule is BattleTellTestingRule.Hold or BattleTellTestingRule.Live;

    /// <summary>Whether a line is shown in the battle; the test of the hooks on the Battle connection.</summary>
    public static bool Live => _rule == BattleTellTestingRule.Live;

    /// <summary>The characters marked, those back within <see cref="ReturnedKept"/> included.</summary>
    internal static int Marked => Volatile.Read(ref _marked);

    /// <summary>Whether a character counts as away in a battle now.</summary>
    internal static bool IsAway(int characterId) => Marks.TryGetValue(characterId, out var mark) && mark.Away(Clock());

    /// <summary>The lines kept now.</summary>
    internal static int HeldLines => Volatile.Read(ref _held);

    /// <summary>The kept lines given to their character since the start.</summary>
    internal static long Delivered => Interlocked.Read(ref _delivered);

    /// <summary>The tells answered 6A08 kind 2 since the start: under refuse, or past a bound of hold.</summary>
    internal static long Refused => Interlocked.Read(ref _refused);

    /// <summary>The kept lines dropped by their age since the start.</summary>
    internal static long Expired => Interlocked.Read(ref _expired);

    /// <summary>Sets the rule and forgets every mark and line; a value outside the enum is refused and the rule stays.</summary>
    public static void Use(BattleTellTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.battleTell must be off, refuse, hold or live; the configuration gives {rule:D}.");
        _rule = rule;
        Reset();
    }

    /// <summary>The start line of testing.battleTell.</summary>
    public static string StartLine() => $"Battle tell: {_rule} (" + _rule switch
    {
        BattleTellTestingRule.Refuse =>
            "0506 and 0574 to a character away in a battle, from the retire of its Game connection until its next login or for " +
            $"{LongestAway.TotalMinutes:0} min: 6A08 kind 2, 0x700FA \"The specified character cannot respond.\"; nothing is kept).",
        BattleTellTestingRule.Hold =>
            "0506 and 0574 to a character away in a battle, from the retire of its Game connection until its next login or for " +
            $"{LongestAway.TotalMinutes:0} min: kept, at most {LinesPerCharacter} lines per character, {LinesPerTeller} of one teller and " +
            $"{MaxHeld} in all, for {LongestHeld.TotalMinutes:0} min, and given as a line of kind 0 with id 0 after the 03:0A of its first " +
            "scene other than Results; nothing back to the teller, as for a tell delivered; past a bound 6A08 kind 2).",
        BattleTellTestingRule.Live => LiveLine(),
        _ => "0506 and 0574 to a character away in a battle: 6A08 kind 1, 0x700F9 \"Unable to find the specified character.\", as " +
             "for every character without an open Game connection).",
    };

    /// <summary>The warning of a configuration under which no tell reaches the lookup; null when one of the two chats does.</summary>
    public static string? Warning() => On && !TownChat.Retail && !RoomChat.On
        ? $"Battle tell: {_rule} has no effect: neither testing.townChat nor testing.roomChat is retail, so no tell reaches the lookup."
        : null;

    public static void Leaving(long connectionId, BattleAdmission admission)
    {
        ArgumentNullException.ThrowIfNull(admission);
        SocialPresence.HookProbe?.Invoke("BattleTell.Leaving", connectionId);
        if (connectionId <= 0 || admission.CharacterId <= 0)
            return;
        var fresh = new Mark(admission.AccountId, admission.CharacterId, connectionId, Clock());
        while (true)
        {
            if (Marks.TryGetValue(admission.CharacterId, out var old))
            {
                if (connectionId <= old.SourceConnectionId || Marks.TryUpdate(admission.CharacterId, fresh, old))
                    return;
                continue;
            }
            if (Interlocked.Increment(ref _marked) > MaxAway)
            {
                Interlocked.Decrement(ref _marked);
                return;
            }
            if (Marks.TryAdd(admission.CharacterId, fresh))
                return;
            Interlocked.Decrement(ref _marked);
        }
    }

    /// <summary>
    /// The characters away without an open connection, added after the open connections of a tell's lookup: the connection they left by,
    /// body 0 and scene 0.
    /// </summary>
    internal static void AddAway(List<ScenePresence.ChatPeer> roster)
    {
        ArgumentNullException.ThrowIfNull(roster);
        Sweep();
        if (Marked == 0)
            return;
        var now = Clock();
        var open = new HashSet<int>(roster.Count);
        foreach (var peer in roster)
            open.Add(peer.CharacterId);
        HashSet<int>? back = null;
        foreach (var (character, mark) in Marks)
        {
            if (open.Contains(character))
                continue;
            if (mark.Away(now))
                roster.Add(new ScenePresence.ChatPeer(mark.SourceConnectionId, 0, 0, mark.AccountId, character));
            else if (mark.Returned)
                (back ??= []).Add(character);
        }
        if (back is not null)
            roster.AddRange(ScenePresence.ChatRoster(0, out _).Where(peer => back.Contains(peer.CharacterId)));
    }

    internal static bool TryKeep(GameSessionContext session, ScenePresence.ChatPeer target, ReadOnlySpan<byte> name, ushort origin,
        ReadOnlySpan<byte> text, out GameProtocolResult answer)
    {
        ArgumentNullException.ThrowIfNull(session);
        answer = GameProtocolResult.None;
        // The mark first and the clock after it.
        var left = Marks.TryGetValue(target.CharacterId, out var mark) && mark.SourceConnectionId == target.ConnectionId;
        var now = Clock();
        var away = left && (mark!.Returned || mark.Away(now));
        if (!away && (!Holds || !Queues.ContainsKey(target.CharacterId)))
            return false;
        var where = away ? "away in a battle" : "back, behind its kept lines";
        if (Holds)
        {
            var kept = Keep(target.CharacterId, new Held(session.CharacterId, now, TownChat.BuildTell(0, TownChat.TellLine, name, origin, text),
                Live ? BattleLineOf(session, name, origin, text) : null), away, out var lines);
            if (kept is null)
                return false;
            if (kept.Value)
            {
                Write($"battle tell: Game[{session.ConnectionId}] tell to character {target.CharacterId}, {where}: kept ({lines} of {LinesPerCharacter}).");
                if (Live) Pump(target.CharacterId, resend: false);
                // testing.communicationSettings retail: a character that set itself Away answers the tell now, as it was spoken.
                if (CommunicationSettings.On) answer = CommunicationSettings.TellAnswer(session, target.CharacterId);
                return true;
            }
        }
        Interlocked.Increment(ref _refused);
        Write($"battle tell: Game[{session.ConnectionId}] tell to character {target.CharacterId}, {where}: " +
            (Holds ? "a bound of the kept lines is reached; " : "") + "6A08 kind 2 (0x700FA \"The specified character cannot respond.\").");
        answer = GameProtocolResult.One(TownChat.BuildTell(0, TownChat.TellUnable, [], []));
        return true;
    }

    /// <summary>
    /// Appends a line to those of a character: true kept, false past a bound, null when no lines stand and <paramref name="open"/> does not
    /// ask for them (the last ones have just been given).
    /// </summary>
    private static bool? Keep(int character, Held line, bool open, out int lines)
    {
        lines = 0;
        while (true)
        {
            if (!Queues.TryGetValue(character, out var queue))
            {
                if (!open)
                    return null;
                queue = Queues.GetOrAdd(character, static _ => new Queue());
            }
            lock (queue.Gate)
            {
                if (queue.Closed)
                    continue;
                if (!queue.Delivering)
                    DropOld(queue, line.At);
                var room = queue.Lines.Count < LinesPerCharacter &&
                    queue.Lines.Count(held => held.TellerCharacterId == line.TellerCharacterId) < LinesPerTeller;
                if (room && Interlocked.Increment(ref _held) > MaxHeld)
                {
                    Interlocked.Decrement(ref _held);
                    room = false;
                }
                // Under live a line gets its number here, where it gets its place in the order: a place takes a number up to its last one
                // for a line it has shown (ShowHere).
                if (room)
                    queue.Lines.Add(line.Shown is { } shown ? line with { Shown = shown with { Id = Interlocked.Increment(ref _lineId) } } : line);
                lines = queue.Lines.Count;
                CloseEmpty(character, queue);
                return room;
            }
        }
    }

    /// <summary>After each packet of a Game connection, outside its send gate (<see cref="PacketHooks"/>).</summary>
    internal static void After(GameSessionContext session, ReadOnlySpan<byte> packet)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (packet.Length < 2 || session.CharacterId <= 0)
            return;
        switch ((GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(packet))
        {
            case GameOpcode.Login:
                session.HeldTellsReady = false;
                Back(session);
                Sweep();
                return;
            case GameOpcode.GameSync when packet.Length == SyncLength:
                session.HeldTellsReady = session.PendingSceneKey == 0 &&
                    session.CurrentSceneKey is not (0 or FriendPresence.ResultsSceneKey);
                Back(session);
                Sweep();
                return;
            default:
                if (session.HeldTellsReady && HeldLines != 0 && session.PendingSceneKey == 0)
                    Give(session);
                return;
        }
    }

    /// <summary>The character is back: a connection later than the one it left by carries it.</summary>
    private static void Back(GameSessionContext session)
    {
        if (Marks.TryGetValue(session.CharacterId, out var mark) && session.ConnectionId > mark.SourceConnectionId)
            mark.Return(Clock());
    }

    /// <summary>Whether a battle retired this connection, or a later one, of its character.</summary>
    private static bool LeftBy(GameSessionContext session)
        => Marks.TryGetValue(session.CharacterId, out var mark) && session.ConnectionId <= mark.SourceConnectionId;

    /// <summary>
    /// Gives the character its lines, oldest first, one push each, at most the <see cref="LinesPerCharacter"/> that stand now; those a tell
    /// adds meanwhile follow at the next packet.
    /// </summary>
    private static void Give(GameSessionContext session)
    {
        if (!Queues.TryGetValue(session.CharacterId, out var queue))
            return;
        Held[] lines;
        BattleLine? unsure;
        lock (queue.Gate)
        {
            if (queue.Closed || queue.Delivering)
                return;
            DropOld(queue, Clock());
            unsure = TakeUnanswered(session.CharacterId, queue);
            lines = [.. queue.Lines];
            queue.Delivering = !CloseEmpty(session.CharacterId, queue);
        }
        if (unsure is not null)
            Unanswered(unsure);
        if (lines.Length == 0)
            return;
        var given = 0;
        try
        {
            foreach (var line in lines)
            {
                if (LeftBy(session) || !ScenePresence.TryPush(session.ConnectionId, [line.Packet], $"held tell to Game[{session.ConnectionId}]"))
                    break;
                given++;
            }
        }
        finally
        {
            lock (queue.Gate)
            {
                queue.Lines.RemoveRange(0, given);
                queue.Delivering = false;
                CloseEmpty(session.CharacterId, queue);
            }
            Interlocked.Add(ref _held, -given);
            Interlocked.Add(ref _delivered, given);
        }
    }

    /// <summary>Under the queue's lock: drops the lines older than <see cref="LongestHeld"/>, which are its first ones.</summary>
    private static void DropOld(Queue queue, long now)
    {
        var old = queue.Lines.RemoveAll(line => now - line.At >= (long)LongestHeld.TotalMilliseconds);
        if (old == 0)
            return;
        if (queue.Lines.Count == 0 || queue.Lines[0].Shown != queue.InFlight)
            queue.InFlight = null;
        Interlocked.Add(ref _held, -old);
        Interlocked.Add(ref _expired, old);
    }

    /// <summary>
    /// Under the queue's lock: a queue without lines is closed and leaves the map, so a character without lines holds nothing.
    /// </summary>
    private static bool CloseEmpty(int character, Queue queue)
    {
        if (queue.Lines.Count != 0 || queue.Delivering)
            return false;
        queue.Closed = true;
        Queues.TryRemove(KeyValuePair.Create(character, queue));
        return true;
    }

    /// <summary>
    /// At most once per <see cref="SweepEvery"/>, on the thread of a tell, a login or a scene entry: the marks of characters back or away
    /// too long and the lines too old leave.
    /// </summary>
    private static void Sweep()
    {
        var now = Clock();
        var due = Interlocked.Read(ref _nextSweep);
        if (now < due || Interlocked.CompareExchange(ref _nextSweep, now + (long)SweepEvery.TotalMilliseconds, due) != due)
            return;
        foreach (var pair in Marks)
            if (pair.Value.Spent(now) && Marks.TryRemove(pair))
                Interlocked.Decrement(ref _marked);
        foreach (var (character, queue) in Queues)
            lock (queue.Gate)
                if (!queue.Closed && !queue.Delivering)
                {
                    DropOld(queue, now);
                    CloseEmpty(character, queue);
                }
    }

    /// <summary>Forgets every mark and every line and starts the counts again.</summary>
    internal static void Reset()
    {
        foreach (var pair in Marks)
            if (Marks.TryRemove(pair))
                Interlocked.Decrement(ref _marked);
        foreach (var (character, queue) in Queues)
            lock (queue.Gate)
                if (!queue.Closed && !queue.Delivering)
                {
                    Interlocked.Add(ref _held, -queue.Lines.Count);
                    queue.Lines.Clear();
                    queue.InFlight = null;
                    CloseEmpty(character, queue);
                }
        Interlocked.Exchange(ref _delivered, 0);
        Interlocked.Exchange(ref _refused, 0);
        Interlocked.Exchange(ref _expired, 0);
        Interlocked.Exchange(ref _nextSweep, long.MinValue);
        ResetLive();
    }

    private static void Write(string line)
    {
        if (Lines.Admit(line) is { } admitted)
            ConsoleLog.Info(admitted);
    }
}
