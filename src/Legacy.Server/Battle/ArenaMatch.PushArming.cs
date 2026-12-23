using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    private static PushArmingTestingRule _pushArmingRule = PushArmingTestingRule.Off;

    /// <summary>The rule of every match created afterwards (set once at start).</summary>
    public static void UsePushArmingRule(PushArmingTestingRule rule) => _pushArmingRule = rule;

    public static PushArmingTestingRule PushArmingRule => _pushArmingRule;

    public const int PushHoldLimit = 1024;

    private readonly PushArmingTestingRule _pushArming = _pushArmingRule;
    private readonly Seat?[] _armedSeat = new Seat?[ArenaBattleCodec.RoleCount];
    private readonly List<byte[]>?[] _pushHold = new List<byte[]>?[ArenaBattleCodec.RoleCount];

    /// <summary>Seats hold their pushes until armed under report, and under battleLocks lean.</summary>
    private bool HoldsPushes => _pushArming == PushArmingTestingRule.Report || LeanLocks;

    /// <summary>A push to a populated seat that is not armed yet goes to its hold (true); false sends it.</summary>
    private bool HoldUntilArmed(Seat seat, IReadOnlyList<byte[]> packets)
    {
        if (!HoldsPushes || !seat.Populated || !seat.Connected ||
            ReferenceEquals(_armedSeat[seat.Participant], seat))
            return false;
        var hold = _pushHold[seat.Participant] ??= new List<byte[]>(packets.Count);
        if (hold.Count + packets.Count > PushHoldLimit)
        {
            _armedSeat[seat.Participant] = seat;
            var all = new byte[hold.Count + packets.Count][];
            hold.CopyTo(all);
            for (var index = 0; index < packets.Count; index++)
                all[hold.Count + index] = packets[index];
            ArenaBattleChannel.TrySend(seat.Session.ConnectionId, all);
            hold.Clear();
            AuthorityLine($"p{seat.Participant} released unarmed after {(_clock() - seat.PopulatedAt).TotalMilliseconds:0} ms: " +
                $"the hold reached {PushHoldLimit} pushes; {all.Length} sent in their order.");
            return true;
        }
        hold.AddRange(packets);
        return true;
    }

    /// <summary>The settlement pair after the end: held like any push while its seat is not armed.</summary>
    private void SendAfterFinish(long connection, byte[][] packets)
    {
        if (HoldsPushes)
            lock (_gate)
                foreach (var seat in _seats)
                    if (seat is not null && seat.Session.ConnectionId == connection && HoldUntilArmed(seat, packets))
                        return;
        ArenaBattleChannel.TrySend(connection, packets);
    }

    /// <summary>The seat's first report after its population: the held pushes go out first, in their order.</summary>
    private void ArmSeat(int participant, Seat seat)
    {
        if (!HoldsPushes || ReferenceEquals(_armedSeat[participant], seat))
            return;
        _armedSeat[participant] = seat;
        var hold = _pushHold[participant];
        var held = hold?.Count ?? 0;
        if (held > 0)
            ArenaBattleChannel.TrySend(seat.Session.ConnectionId, hold!.ToArray());
        hold?.Clear();
        AuthorityLine($"p{participant} armed after {(_clock() - seat.PopulatedAt).TotalMilliseconds:0} ms: {held} pushes held.");
    }

    /// <summary>A seat bound again or gone: nothing held, not armed.</summary>
    private void ForgetArming(int participant)
    {
        _armedSeat[participant] = null;
        _pushHold[participant]?.Clear();
    }
}
