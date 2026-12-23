using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    public const byte ResonanceAdvance = 39;
    public const int ResonanceLargestDivisor = 4;

    /// <summary>The part of an item one teammate gets: the whole over the teammates, at most over 4.</summary>
    public static int ResonanceShare(int amount, int teammates) =>
        teammates <= 0 ? 0 : amount / Math.Min(teammates, ResonanceLargestDivisor);

    private void Resonate(int participant, byte kind, Dictionary<long, List<byte[]>> outbound)
    {
        if (!AdvanceEffectsOn || AdvanceInForce(participant) != ResonanceAdvance || Find(participant) is not { } holder)
            return;
        var life = LifeOfItem(kind);
        if (life == 0 && kind is not (AxeKind or ArmorKind or BootsKind))
            return;
        var mates = Participants.Where(item => item.Index != participant && item.Team == holder.Team && !_gone[item.Index]).ToArray();
        if (mates.Length == 0)
            return;
        var now = _clock();
        foreach (var mate in mates)
        {
            var m = mate.Index;
            if (_down[m] || _health[m] == 0)
                continue;
            if (life > 0)
            {
                HealPlayer(m, ResonanceShare(life, mates.Length), outbound);
                continue;
            }
            var share = TimeSpan.FromTicks(ItemTimer.Ticks / Math.Min(mates.Length, ResonanceLargestDivisor));
            ref var until = ref (kind == AxeKind ? ref _attackUpUntil[m] : ref kind == ArmorKind ? ref _defenseUpUntil[m] : ref _speedUpUntil[m]);
            until = ExtendTimer(until, now, share);
            var flags = StatusOf(m, now) | (_guardOn[m] ? GuardFlag : 0);
            foreach (var seat in PopulatedSeats(-1))
                Queue(outbound, seat.Participant, ArenaBattleCodec.Status(new ArenaBattleCodec.Events(),
                    ArenaBattleCodec.RoleOf(seat.Participant, m), flags));
        }
        if (_advanceTrace++ < 40)
            ConsoleLog.Info($"Arena match {Id}: p{participant}'s Resonance shares item kind {kind} with {mates.Length} teammate(s): " +
                (life > 0 ? $"{ResonanceShare(life, mates.Length)} Life each" : $"{ItemTimer.TotalSeconds / Math.Min(mates.Length, ResonanceLargestDivisor):0.#} s each") + ".");
    }
}
