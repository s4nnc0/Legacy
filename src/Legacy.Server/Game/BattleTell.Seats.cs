using System.Collections.Concurrent;
using System.Text;
using Legacy.Server.Battle;
using Legacy.Server.Battle.Split;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game;

/// <summary>The one outside the battle that a line of it goes back to: who it is and the name its lines carry.</summary>
internal sealed record TellOutsider(int AccountId, int CharacterId, byte[] Label);

internal sealed class BattleTellSeat(BattleSessionContext session, ArenaMatch? match, int participant)
{
    /// <summary>
    /// The lines a client sends in one window at most: 5 of every kind together per 5000 ms of its clock; three more for lines held up on
    /// the way.
    /// </summary>
    public const int LinesPerWindow = 8;

    public const long WindowMilliseconds = 5000;

    private long _windowStart = long.MinValue / 2;
    private int _windowLines;

    /// <summary>A leaf but for the match lock of <see cref="ArenaMatch.TryTell"/>; no line, no storage inside it.</summary>
    public object Gate { get; } = new();

    public BattleSessionContext Session { get; } = session;
    public int AccountId { get; } = session.Admission!.AccountId;
    public int CharacterId { get; } = session.Admission!.CharacterId;

    /// <summary>The last one outside, set by a line shown or by "@name" of the client; it ends with the place.</summary>
    public TellOutsider? Last { get; set; }

    /// <summary>Whether the town was told of the appearance (the Battle process; one thread, the connection's own).</summary>
    public bool Announced { get; set; }

    /// <summary>The last line shown here and the town that numbered it.</summary>
    public (Guid Town, long Id) LastShown { get; set; }

    /// <summary>Under the gate: whether the client's next line is one more than it can send.</summary>
    public bool Over(long now)
    {
        if (now - _windowStart >= WindowMilliseconds)
            (_windowStart, _windowLines) = (now, 0);
        return ++_windowLines > LinesPerWindow;
    }

    /// <summary>
    /// Event 50 of each text, channel 1, the speaker the listener's own place, on this connection alone; false when the battle does not
    /// show it: it is over, or the connection is gone.
    /// </summary>
    public bool Write(IReadOnlyList<byte[]> texts)
    {
        if (match is not null)
            return match.TryTell(participant, Session, texts);
        // A battle of one player: 64:02 leaves 500 ms after the phase ends (BattleProtocolResult.Terminal), behind these pushes.
        return Session.Phase == BattleSessionPhase.Active && ArenaBattleChannel.TrySend(Session.ConnectionId,
            [.. texts.Select(text => ArenaBattleCodec.Chat(new ArenaBattleCodec.Events(), ArenaMatch.TellChannel, (byte)participant, text)
                .Build(Session.LastWorldEventSequence))]);
    }
}

public static partial class BattleTell
{
    /// <summary>The places of the battles of this process, by character: one per Battle connection.</summary>
    private static readonly ConcurrentDictionary<int, BattleTellSeat> Seats = new();

    internal static bool SeatsBehindLink { get; set; }

    /// <summary>After a class-65 report of a place, outside the match lock, on the thread of its connection.</summary>
    internal static void Heard(BattleSessionContext session, ArenaMatch? match, int participant, List<byte[]>? spoken, IGameRepository repository)
    {
        ArgumentNullException.ThrowIfNull(session);
        var seat = session.TellSeat;
        if (seat is null)
        {
            if (session.Admission is not { CharacterId: > 0 } admission ||
                !(match?.HasAppeared(participant, session) ?? session.Phase == BattleSessionPhase.Active))
                return;
            seat = new BattleTellSeat(session, match, participant);
            session.TellSeat = seat;
            Seats.AddOrUpdate(admission.CharacterId, seat, (_, old) => old.Session.ConnectionId > session.ConnectionId ? old : seat);
            if (!LinkTells.InBattleProcess)
                Pump(seat.CharacterId, resend: false);
        }
        // No live link, or a full lane, takes the word: the next report brings it again.
        if (!seat.Announced && LinkTells.InBattleProcess)
            seat.Announced = LinkTells.Ready(seat.AccountId, seat.CharacterId);
        if (spoken is null)
            return;
        foreach (var text in spoken)
        {
            TellOutsider? last;
            lock (seat.Gate)
            {
                if (seat.Over(Clock()))
                    continue;
                last = seat.Last;
            }
            if (text.Length == 0)
                continue;
            if (LinkTells.InBattleProcess ? LinkTells.Spoken(seat.AccountId, seat.CharacterId, last, text)
                    : Said(new SaidLine(seat.AccountId, seat.CharacterId, last, text, repository)))
                continue;
            // The town cannot be asked now: the line is not sent, and its writer is told so.
            if (WantedOf(text) is { Name: { } wanted })
                Note(seat, wanted, CannotRespond);
            else if (last is not null)
                Note(seat, last.Label, CannotRespond);
        }
    }

    /// <summary>
    /// A report of a battle of one player (Campaign, quest, First Battle): <see cref="Heard"/> with the texts read from its events; a
    /// payload too short for one is not read a second time.
    /// </summary>
    internal static void HeardAlone(BattleSessionContext session, ReadOnlySpan<byte> payload, IGameRepository repository)
    {
        List<byte[]>? spoken = null;
        if (payload.Length > ArenaMatch.ChatBytes && ArenaBattleCodec.TryReadEvents(payload, out var events))
            foreach (var item in events)
                if (ArenaMatch.OwnTell(payload, item, 0) is { } text)
                    (spoken ??= []).Add(text);
        Heard(session, null, 0, spoken, repository);
    }

    /// <summary>The Battle connection ended: its place goes, and with it the last one outside.</summary>
    internal static void SeatClosed(BattleSessionContext session)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (session.TellSeat is not { } seat)
            return;
        session.TellSeat = null;
        Seats.TryRemove(KeyValuePair.Create(seat.CharacterId, seat));
    }

    /// <summary>Shows a line at the character's place in this process, once per number of its town.</summary>
    internal static bool ShowHere(int accountId, int characterId, Guid town, long id, TellOutsider? teller, ReadOnlySpan<byte> label,
        ReadOnlySpan<byte> text)
    {
        if (!Seats.TryGetValue(characterId, out var seat) || seat.AccountId != accountId)
            return false;
        var lines = text.IsEmpty ? [] : BattleTellText.Lines(label, text);
        lock (seat.Gate)
        {
            if (id != 0 && seat.LastShown.Town == town && id <= seat.LastShown.Id)
                return true;
            if (lines.Count != 0 && !seat.Write(lines))
                return false;
            if (teller is not null)
                seat.Last = teller;
            if (id != 0)
                seat.LastShown = (town, id);
            return true;
        }
    }

    private static void Note(BattleTellSeat seat, ReadOnlySpan<byte> label, string what)
    {
        var lines = BattleTellText.Lines(label, Encoding.UTF8.GetBytes(what));
        lock (seat.Gate)
            seat.Write(lines);
    }
}
