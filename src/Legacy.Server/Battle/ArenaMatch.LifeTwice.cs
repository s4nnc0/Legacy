using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    public const byte LifeTwiceAdvance = 15;

    private readonly bool[] _lifeTwice = new bool[ArenaBattleCodec.RoleCount];

    private int LifeFactor(int participant) => _lifeTwice[participant] ? 2 : 1;

    public bool HasLifeTwice(int participant) { lock (_gate) return _lifeTwice[participant]; }

    private void DoubleLife(int participant)
    {
        var life = Math.Max(2 * _health[participant], 100);
        _lifeTwice[participant] = true;
        _maximum[participant] = TemperedMaximum(participant);
        if ((ConfigurationFlags & NoLifeGain) == 0)
            _health[participant] = (ushort)Math.Min(life, _maximum[participant]);
        ConsoleLog.Info($"Arena match {Id}: p{participant} advance type {LifeTwiceAdvance}: Life maximum doubled to " +
            $"{_maximum[participant]}, Life {_health[participant]}.");
    }
}
