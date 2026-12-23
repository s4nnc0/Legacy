using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    private static DisconnectTestingRule _disconnectRule = DisconnectTestingRule.Forfeit;

    public static void UseDisconnectRule(DisconnectTestingRule rule) => _disconnectRule = rule;

    public static DisconnectTestingRule DisconnectRule => _disconnectRule;

    public const int DepartedEvent = 25;

    private readonly DisconnectTestingRule _disconnects = _disconnectRule;
    private readonly bool[] _stand = new bool[ArenaBattleCodec.RoleCount];
    private readonly bool[] _spawnSeen = new bool[ArenaBattleCodec.RoleCount * ArenaBattleCodec.RoleCount];
    private readonly bool[] _departedTold = new bool[ArenaBattleCodec.RoleCount * ArenaBattleCodec.RoleCount];

    public static ArenaBattleCodec.Events Departed(ArenaBattleCodec.Events events, int participant, bool left = false)
    {
        if (participant is < 0 or > 24)
            throw new ArgumentOutOfRangeException(nameof(participant));
        return events.Add((DepartedEvent, 7), ((uint)participant, 5), (left ? 1u : 0u, 1));
    }

    public bool IsCom(int participant) { lock (_gate) return _stand[participant]; }

    /// <summary>A viewer received the participant's event 32.</summary>
    private void SawSpawn(int viewer, int participant) =>
        _spawnSeen[viewer * ArenaBattleCodec.RoleCount + participant] = true;

    /// <summary>A seat bound again: its client knows no actor until its population.</summary>
    private void ForgetSpawnsOf(int viewer)
    {
        for (var participant = 0; participant < ArenaBattleCodec.RoleCount; participant++)
        {
            _spawnSeen[viewer * ArenaBattleCodec.RoleCount + participant] = false;
            _departedTold[viewer * ArenaBattleCodec.RoleCount + participant] = false;
        }
    }

    /// <summary>The leaver stays as a COM when the rule allows it and a player is still connected.</summary>
    private void BecomeCom(int participant, Dictionary<long, List<byte[]>> outbound)
    {
        if (_disconnects == DisconnectTestingRule.Forfeit || Outcome is not null || !KeepsComs)
            return;
        _stand[participant] = true;
        TellDeparted(outbound);
        ConsoleLog.Info($"Arena match {Id}: p{participant} left and stays as a COM (event 25); the battle goes on.");
    }

    /// <summary>Event 25 to every connected client that has a COM's actor and has not been told yet.</summary>
    private void TellDeparted(Dictionary<long, List<byte[]>> outbound)
    {
        for (var com = 0; com < ArenaBattleCodec.RoleCount; com++)
        {
            if (!_stand[com])
                continue;
            foreach (var seat in PopulatedSeats(com))
            {
                var slot = seat.Participant * ArenaBattleCodec.RoleCount + com;
                if (!_spawnSeen[slot] || _departedTold[slot])
                    continue;
                _departedTold[slot] = true;
                Queue(outbound, seat.Participant, Departed(new ArenaBattleCodec.Events(), com));
            }
        }
    }

    /// <summary>A team keeps a COM on the field while some player is connected.</summary>
    private bool HoldsForCom(int participant) => _stand[participant] && KeepsComs;
}
