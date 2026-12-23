namespace Legacy.Server.Battle;

/// <summary>C2S 16 is how a client tells the state of an actor it owns: 1 burning, 2 frozen, +4 stunned.</summary>
public sealed partial class ArenaMatch
{
    public const int ElementStateEvent = 16;
    public const int ElementStateBits = 10;

    /// <summary>C2S 16 state bit 1: frozen.</summary>
    public const byte FrozenElementState = 2;

    private readonly byte[] _ownElementState = new byte[ArenaBattleCodec.RoleCount];
    private readonly int[] _ownElementStateFall = new int[ArenaBattleCodec.RoleCount];
    private readonly Seat?[] _ownElementStateSeat = new Seat?[ArenaBattleCodec.RoleCount];
    private readonly bool[] _frozenInReport = new bool[ArenaBattleCodec.RoleCount];

    /// <summary>The C2S 16 of the reporter's own role 0 in one report, before its hits are judged.</summary>
    private void NoteOwnElementStates(int participant, ReadOnlySpan<byte> payload, IReadOnlyList<ArenaBattleCodec.ClientEvent> events)
    {
        var frozen = (OwnElementState(participant) & FrozenElementState) != 0;
        foreach (var item in events)
        {
            if (item.Id != ElementStateEvent || item.BodyLength != ElementStateBits || ArenaBattleCodec.ReadBits(payload, item.BodyOffset, 7) != 0)
                continue;
            var state = (byte)ArenaBattleCodec.ReadBits(payload, item.BodyOffset + 7, 3);
            (_ownElementState[participant], _ownElementStateFall[participant], _ownElementStateSeat[participant]) =
                (state, _withdrawals[participant], _seats[participant]);
            frozen |= (state & FrozenElementState) != 0;
        }
        _frozenInReport[participant] = frozen;
    }

    /// <summary>The last state the player's own client sent for its role 0; 0 before any, after its next fall or on a new seat.</summary>
    private byte OwnElementState(int participant) =>
        ReferenceEquals(_ownElementStateSeat[participant], _seats[participant]) && _ownElementStateFall[participant] == _withdrawals[participant]
            ? _ownElementState[participant]
            : (byte)0;

    /// <summary>The player was frozen when the report being judged began, or a C2S 16 of that report froze it.</summary>
    private bool FrozenInReport(int participant) => _frozenInReport[participant];
}
