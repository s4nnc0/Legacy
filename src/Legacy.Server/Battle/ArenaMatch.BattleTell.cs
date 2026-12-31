namespace Legacy.Server.Battle;

/// <summary>The places of a match for the tells from outside it (testing.battleTell live, <see cref="Game.BattleTell"/>).</summary>
public sealed partial class ArenaMatch
{
    /// <summary>The channel of a tell in events 21 and 50.</summary>
    public const byte TellChannel = 1;

    private readonly List<byte[]>?[] _ownTells = new List<byte[]>?[ArenaBattleCodec.RoleCount];

    /// <summary>
    /// Whether the place is this connection's and stands in the battle: its population answer was written before the report this follows
    /// was read, so an event sent now comes after it.
    /// </summary>
    internal bool HasAppeared(int participant, BattleSessionContext session)
    {
        lock (_gate)
            return Outcome is null && _seats[participant] is { Connected: true, Populated: true } seat && ReferenceEquals(seat.Session, session);
    }

    /// <summary>
    /// Sends the texts to the place and to nobody else; false when the battle is over, or the place is no longer this connection's.
    /// </summary>
    internal bool TryTell(int participant, BattleSessionContext session, IReadOnlyList<byte[]> texts)
    {
        lock (_gate)
            return Outcome is null && _seats[participant] is { Connected: true, Populated: true } seat && ReferenceEquals(seat.Session, session) &&
                ArenaBattleChannel.TrySend(session.ConnectionId, [.. texts.Select(text =>
                    ArenaBattleCodec.Chat(new ArenaBattleCodec.Events(), TellChannel, (byte)participant, text).Build(seat.Sequence))]);
    }

    /// <summary>The text of a C2S event 21 on channel 1 to <paramref name="own"/>, up to its NUL; null for any other event.</summary>
    internal static byte[]? OwnTell(ReadOnlySpan<byte> payload, ArenaBattleCodec.ClientEvent item, int own)
    {
        if (item.Id != ChatEvent || item.BodyLength != ChatBodyBits || ArenaBattleCodec.ReadBits(payload, item.BodyOffset, 4) != TellChannel ||
            (int)ArenaBattleCodec.ReadBits(payload, item.BodyOffset + 4, 5) != own)
            return null;
        var text = new byte[ChatBytes];
        for (var index = 0; index < ChatBytes; index++)
            text[index] = (byte)ArenaBattleCodec.ReadBits(payload, item.BodyOffset + 9 + index * 8, 8);
        return Game.BattleTellText.Of(text);
    }

    /// <summary>Under the match lock, in the report of the place itself.</summary>
    private void NoteOwnTell(int participant, byte[] text) => (_ownTells[participant] ??= []).Add(Game.BattleTellText.Of(text));

    /// <summary>What the report just handled wrote to its own place; the lines leave the match.</summary>
    internal List<byte[]>? TakeOwnTells(int participant) => Interlocked.Exchange(ref _ownTells[participant], null);
}
