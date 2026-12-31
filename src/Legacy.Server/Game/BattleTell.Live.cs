using System.Collections.Concurrent;
using System.Text;
using Legacy.Server.Battle.Split;
using Legacy.Server.Diagnostics;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game;

/// <summary>testing.battleTell live: a tell from outside a battle shown in it, and the way back.</summary>
public static partial class BattleTell
{
    /// <summary>The texts of 0x700F9 and 0x700FA behind a name.</summary>
    internal const string CannotBeFound = "cannot be found.", CannotRespond = "cannot respond.";

    /// <summary>The lines out of battles waiting for the town at most; past it a line is refused.</summary>
    public const int MaxSaid = 1024;

    /// <summary>How long the Battle process's answer is waited for before the line is sent again under its number.</summary>
    internal static readonly TimeSpan AnswerWithin = TimeSpan.FromSeconds(5);

    /// <summary>What a battle shows of a kept line: its number, who wrote it, the name its line carries and the text.</summary>
    internal sealed record BattleLine(long Id, int TellerAccountId, int TellerCharacterId, byte[] Label, byte[] Text);

    /// <summary>A line out of a battle: its writer, the last one outside at its place, the text and the storage of the names.</summary>
    internal readonly record struct SaidLine(int AccountId, int CharacterId, TellOutsider? Last, byte[] Text, IGameRepository Repository);

    /// <summary>The characters whose last one outside is held at most; past it the memory starts anew.</summary>
    internal const int MaxLast = 4096;

    private static readonly ConcurrentQueue<SaidLine> SaidLines = new();
    private static readonly ConcurrentDictionary<int, TellOutsider> LastOnes = new();
    private static long _lineId;
    private static int _said;
    private static int _saying;
    private static long _unanswered;

    internal static Action<int>? RefusedProbe { get; set; }

    private static string LiveLine() =>
        "0506 and 0574 to a character away in a battle: shown there at once as S2C event 50, channel 1, its own place, \"[name] text\" in at " +
        $"most {BattleTellText.LinesPerTell} lines of {BattleTellText.Characters} characters; what the battle cannot show yet is kept as " +
        $"under hold, at most {LinesPerCharacter} lines per character, {LinesPerTeller} of one teller and {MaxHeld} in all, for " +
        $"{LongestHeld.TotalMinutes:0} min, and given at its first appearance in the battle or in its first scene other than Results; " +
        "C2S event 21 to the own place: a tell to the last one outside who wrote, or to the character of \"@name \", its refusal shown " +
        "as a line of the same kind).";

    internal static byte[] LabelOf(ReadOnlySpan<byte> name, ushort origin) =>
        origin != 0 && OriginSuffix.TextFor(origin) is { } suffix ? [.. name, (byte)'.', .. Encoding.UTF8.GetBytes(suffix)] : name.ToArray();

    /// <summary>A line of the session's character, still without its number (<see cref="Keep"/> gives it).</summary>
    private static BattleLine BattleLineOf(GameSessionContext session, ReadOnlySpan<byte> name, ushort origin, ReadOnlySpan<byte> text) =>
        new(0, session.AccountId, session.CharacterId, LabelOf(name, origin),
            (text.Length <= TownChat.TextBytes ? text : text[..TownChat.TextBytes]).ToArray());

    /// <summary>
    /// The one outside whose line the character's battle showed last, or whom its last "@name" named; null when there is none.
    /// </summary>
    internal static TellOutsider? LastOutside(int character) => LastOnes.GetValueOrDefault(character);

    internal static void KeepLast(int character, TellOutsider last)
    {
        if (LastOnes.Count >= MaxLast && !LastOnes.ContainsKey(character))
            LastOnes.Clear();
        LastOnes[character] = last;
    }

    // ---- into the battle

    /// <summary>Hands the kept lines of a character that is in a battle to it, in order, until one is not taken.</summary>
    private static void Pump(int character, bool resend)
    {
        while (Queues.TryGetValue(character, out var queue))
        {
            BattleLine line;
            BattleLine? unsure = null;
            var here = false;
            var stop = false;
            lock (queue.Gate)
            {
                if (queue.Closed)
                    return;
                if (queue.Delivering)
                {
                    queue.Again = true;
                    return;
                }
                queue.Again = false;
                DropOld(queue, Clock());
                if (!Marks.TryGetValue(character, out var mark) || !mark.Away(Clock()))
                {
                    CloseEmpty(character, queue);
                    return;
                }
                if (queue.InFlight is not null && queue.InFlightFor != mark.SourceConnectionId)
                    unsure = TakeUnanswered(character, queue);
                else if (queue.InFlight is not null && !resend && Clock() - queue.InFlightAt < (long)AnswerWithin.TotalMilliseconds)
                {
                    queue.Again = true;
                    return;
                }
                if (CloseEmpty(character, queue) || queue.Lines[0].Shown is not { } first)
                {
                    stop = true;
                    line = null!;
                }
                else
                {
                    line = first;
                    here = !SeatsBehindLink && Seats.ContainsKey(character);
                    if (here)
                        (queue.Delivering, queue.InFlight) = (true, null);
                    else
                        (queue.InFlight, queue.InFlightFor, queue.InFlightAt) = (line, mark.SourceConnectionId, Clock());
                }
            }
            if (unsure is not null)
                Unanswered(unsure);
            if (stop)
                return;
            resend = false;
            var account = AccountOf(character);
            if (!here)
            {
                // The answer of the Battle process goes on from here (Answered); a line no link takes stays kept.
                if (LinkTells.Show(account, character, line))
                    return;
                RefusedProbe?.Invoke(character);
                lock (queue.Gate)
                {
                    if (!ReferenceEquals(queue.InFlight, line))
                        return;
                    queue.InFlight = null;
                    if (!queue.Again)
                        return;
                }
                continue;
            }
            var shown = false;
            try
            {
                shown = ShowHere(account, character, Guid.Empty, line.Id, new TellOutsider(line.TellerAccountId, line.TellerCharacterId, line.Label), line.Label, line.Text);
            }
            finally
            {
                lock (queue.Gate)
                {
                    queue.Delivering = false;
                    if (shown)
                        Taken(character, queue);
                    shown |= queue.Again;
                    CloseEmpty(character, queue);
                }
            }
            if (!shown)
                return;
        }
    }

    /// <summary>The Battle process's word on a line, on the reader of the link: shown, it leaves the queue and the next one goes.</summary>
    internal static void Answered(int character, long id, bool shown)
    {
        if (!Queues.TryGetValue(character, out var queue))
            return;
        bool again;
        lock (queue.Gate)
        {
            if (queue.InFlight is not { } line || line.Id != id)
                return;
            queue.InFlight = null;
            if (shown)
                Taken(character, queue);
            again = shown || queue.Again;
            queue.Again = false;
            CloseEmpty(character, queue);
        }
        if (again)
            Pump(character, resend: false);
    }

    /// <summary>A character appeared in a battle of the Battle process.</summary>
    internal static void Appeared(int character) => Pump(character, resend: false);

    /// <summary>A new link to the Battle process: every kept line is tried again, those without an answer too.</summary>
    internal static void LinkUp()
    {
        foreach (var character in Queues.Keys)
            Pump(character, resend: true);
    }

    /// <summary>Under the queue's lock: its first line was shown.</summary>
    private static void Taken(int character, Queue queue)
    {
        if (queue.Lines[0].Shown is { } line)
            KeepLast(character, new TellOutsider(line.TellerAccountId, line.TellerCharacterId, line.Label));
        queue.Lines.RemoveAt(0);
        Interlocked.Decrement(ref _held);
        Interlocked.Increment(ref _delivered);
    }

    /// <summary>Under the queue's lock: the line without an answer, which leaves the queue; null when there is none.</summary>
    private static BattleLine? TakeUnanswered(int character, Queue queue)
    {
        if (queue.InFlight is not { } line)
            return null;
        LastOnes.TryRemove(character, out _);
        queue.InFlight = null;
        queue.Lines.RemoveAt(0);
        Interlocked.Decrement(ref _held);
        return line;
    }

    /// <summary>A line that may have been shown is not given again; its teller hears that the character cannot respond.</summary>
    private static void Unanswered(BattleLine line)
    {
        Interlocked.Increment(ref _unanswered);
        Write($"battle tell: a line of character {line.TellerCharacterId} was sent to a battle and its answer never came; it is not given again.");
        var teller = ScenePresence.ChatRoster(0, out _).Where(peer => peer.CharacterId == line.TellerCharacterId && peer.AccountId == line.TellerAccountId).ToList();
        foreach (var peer in teller)
            ScenePresence.TryPush(peer.ConnectionId, [TownChat.BuildTell(0, TownChat.TellUnable, [], [])], $"tell refusal to Game[{peer.ConnectionId}]");
    }

    private static int AccountOf(int character) => Marks.TryGetValue(character, out var mark) ? mark.AccountId : 0;

    // ---- out of the battle

    /// <summary>"@name text": the name and the text behind it; no name when the text has not that form.</summary>
    internal static (byte[]? Name, byte[] Text) WantedOf(byte[] text)
    {
        var space = text.AsSpan().IndexOf((byte)' ');
        return text[0] == (byte)'@' && space > 1 && space - 1 <= BattleTellText.LabelBytes && text.AsSpan(space).IndexOfAnyExcept((byte)' ') >= 0
            ? (text[1..space], text[(space + 1)..])
            : (null, text);
    }

    /// <summary>Takes a line out of a battle for the town's lookup, which may read the storage.</summary>
    internal static bool Said(SaidLine line)
    {
        if (Interlocked.Increment(ref _said) > MaxSaid)
        {
            Interlocked.Decrement(ref _said);
            return false;
        }
        SaidLines.Enqueue(line);
        if (Interlocked.CompareExchange(ref _saying, 1, 0) == 0)
            ThreadPool.UnsafeQueueUserWorkItem(static _ => SayAll(), null);
        return true;
    }

    private static void SayAll()
    {
        do
        {
            while (SaidLines.TryDequeue(out var line))
            {
                // Nobody outside wrote to this battle yet: the client's "/r" is the one it had before.
                if (line.Last is null && LastOutside(line.CharacterId) is { } before)
                    line = line with { Last = before };
                try
                {
                    Say(line);
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    Write($"battle tell: a line of character {line.CharacterId} out of its battle failed ({exception.GetType().Name}).");
                    Refuse(line, WantedOf(line.Text).Name ?? line.Last?.Label, CannotRespond);
                }
                finally
                {
                    Interlocked.Decrement(ref _said);
                }
            }
            // A full fence: the look at the queue must not move ahead of it, or a line that comes now is left to nobody.
            Interlocked.Exchange(ref _saying, 0);
        }
        while (!SaidLines.IsEmpty && Interlocked.CompareExchange(ref _saying, 1, 0) == 0);
    }

    private static void Say(SaidLine line)
    {
        var (wanted, text) = WantedOf(line.Text);
        if (wanted is null && line.Last is null)
        {
            Write($"battle tell: character {line.CharacterId} answered in its battle, where nobody outside wrote to it; nothing.");
            return;
        }
        // The connection the character left by: closed, its number is nobody else's (testing.chatRates counts its tells there).
        var connection = Marks.TryGetValue(line.CharacterId, out var mark) ? mark.SourceConnectionId : -(long)line.CharacterId;
        if (ChatRateLimiter.Active && ChatRateLimiter.Dropped(connection, ChatRateLimiter.ChatKind.Tell))
            return;
        var session = new GameSessionContext(connection) { AccountId = line.AccountId, CharacterId = line.CharacterId };
        var label = wanted ?? line.Last!.Label;
        var kind = TownChat.FromBattle(session, wanted, line.Last, text, line.Repository, out var target);
        Write($"battle tell: character {line.CharacterId} in its battle to {(target is { } found ? $"character {found.CharacterId}" : "a name no one holds")}: " +
            (kind == TownChat.TellLine ? "a tell of the town." : $"refused, kind {kind}."));
        if (wanted is not null && target is { } named && named.CharacterId != line.CharacterId)
        {
            var last = new TellOutsider(named.AccountId, named.CharacterId, wanted);
            KeepLast(line.CharacterId, last);
            Place(line, last, [], []);
        }
        if (kind != TownChat.TellLine)
            Refuse(line, label, kind == TownChat.TellUnknown ? CannotBeFound : CannotRespond);
    }

    /// <summary>A line the town could not take from the Battle process: its writer is told so.</summary>
    internal static void RefuseUnsaid(int accountId, int characterId, TellOutsider? last, byte[] text) =>
        Refuse(new SaidLine(accountId, characterId, last, text, null!), WantedOf(text).Name ?? last?.Label, CannotRespond);

    private static void Refuse(SaidLine line, byte[]? label, string what)
    {
        if (label is not null)
            Place(line, null, label, Encoding.UTF8.GetBytes(what));
    }

    /// <summary>A line without a number at the writer's own place: shown there or nowhere.</summary>
    private static void Place(SaidLine line, TellOutsider? last, byte[] label, byte[] text)
    {
        if (!SeatsBehindLink && Seats.ContainsKey(line.CharacterId))
            ShowHere(line.AccountId, line.CharacterId, Guid.Empty, 0, last, label, text);
        else
            LinkTells.Show(line.AccountId, line.CharacterId, new BattleLine(0, last?.AccountId ?? 0, last?.CharacterId ?? 0, last?.Label ?? label, text));
    }

    private static void ResetLive()
    {
        Seats.Clear();
        LastOnes.Clear();
        Interlocked.Exchange(ref _unanswered, 0);
    }
}
