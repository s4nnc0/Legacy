using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

/// <summary>Hua Tuo's Journal (44 and the items that carry it): Life +50 when its holder fells a named enemy.</summary>
public sealed partial class ArenaMatch
{
    /// <summary>The highest prototype type whose group leader carries a name tag.</summary>
    public const int NamedPrototypeTypeLimit = 7;

    /// <summary>Hook: a prototype's type (null: the battle's layouts).</summary>
    internal Func<ushort, int?>? PrototypeTypeSeam { get; set; }

    private int _huaTuoLines;

    private bool IsNamed(ArenaNpcField.NpcFall fallen)
    {
        if (!fallen.Leader)
            return false;
        var type = PrototypeTypeSeam?.Invoke(fallen.Source.Prototype) ??
            (Rules.Layouts is { } layouts && layouts.TryGetPrototype(fallen.Source.Prototype, out var prototype) ? prototype.Type : -1);
        return type is >= 0 and <= NamedPrototypeTypeLimit;
    }

    /// <summary>
    /// After an NPC fell to <paramref name="attacker"/>: the Journal's Life when it was a named leader (event 37 to every seat).
    /// </summary>
    private void HealForNamedFall(int attacker, ArenaNpcField.NpcFall fallen, Dictionary<long, List<byte[]>> outbound)
    {
        if ((_serverItems & ServerItemTestingRule.HuaTuo) == 0 || Find(attacker) is not { } holder || _down[attacker] ||
            !BattleSupportItems.CarriesJournal(SpecialItemOf(holder)) || !IsNamed(fallen))
            return;
        var before = _health[attacker];
        _health[attacker] = (ushort)Math.Min(_maximum[attacker], _health[attacker] + BattleSupportItems.HuaTuoLife);
        if (_health[attacker] != before)
            foreach (var seat in PopulatedSeats(-1))
                Queue(outbound, seat.Participant, ArenaBattleCodec.Health(new ArenaBattleCodec.Events(),
                    ArenaBattleCodec.RoleOf(seat.Participant, attacker), _health[attacker]));
        if (_huaTuoLines++ < 20)
            ConsoleLog.Info($"Arena match {Id}: p{attacker} Hua Tuo (item {SpecialItemOf(holder)}): named enemy object " +
                $"{fallen.Source.ObjectId} (prototype {fallen.Source.Prototype}) fell, Life {before} → {_health[attacker]}/{_maximum[attacker]}.");
    }
}
