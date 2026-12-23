namespace Legacy.Server.Battle;

/// <summary>
/// The player's Musou gauge in a PvE battle under <see cref="Configuration.ProgressionTestingRule.Retail"/> (the First Battle 573, the
/// quest battles 574 / 545 / 546).
/// </summary>
internal sealed class PveMusou
{
    /// <summary>The player's role on the wire of every PvE battle.</summary>
    internal const byte Role = 0;

    internal const int UnknownPowerGain = 1;

    /// <summary>A hit the standing player takes gains as a move of this power (165 → 1), after the Arena's pattern.</summary>
    internal const int TakenHitPower = 8;

    /// <summary>Whether a hit the player takes gains at all (one line to switch it off).</summary>
    internal static bool TakenHitGains => true;

    /// <summary>
    /// The thousandths of a unit the player's hits earned beyond the whole units already on the gauge: a hit of power 8 / 10 / 12 with 165
    /// gains 1.32 / 1.65 / 1.98, not ⌊⌋ = 1 each.
    /// </summary>
    private int _gainMilli;

    private readonly BattleMusouGauge _gauge;
    private ushort _held;
    private bool _ended;

    internal PveMusou(BattleMusouGauge gauge)
    {
        _gauge = gauge ?? throw new ArgumentNullException(nameof(gauge));
    }

    internal static PveMusou? For(ushort weapon, byte gender) => BattleMusouCatalog.ForWeapon(weapon, gender) is { } gauge ? new PveMusou(gauge) : null;

    internal ushort Maximum => _gauge.Maximum;
    internal ushort Value => _gauge.Value;
    internal bool Active => _gauge.Active;
    internal int ActionSet => _gauge.ActionSet;
    internal int MusouUpgrades => _gauge.MusouUpgrades;

    /// <summary>Whether the player's event 32 was sent (its role's slot is bound in the client).</summary>
    internal bool Bound { get; private set; }

    /// <summary>Whether the end of the battle began.</summary>
    internal bool Ended => _ended;

    /// <summary>The value the client holds by the model (the last event 38, the withdrawal's or the approval's full gauge).</summary>
    internal ushort Held => _held;

    /// <summary>Whether the next <see cref="Flush"/> has a value to send.</summary>
    internal bool Dirty => _gauge.Value != _held;

    /// <summary>The thousandths of a unit kept to the next hit (below 1000).</summary>
    internal int GainMilli => _gainMilli;

    internal int Gains { get; private set; }
    internal int TakenGains { get; private set; }
    internal int Approvals { get; private set; }
    internal int Updates { get; private set; }
    internal int Spends { get; private set; }
    internal int Withdrawals { get; private set; }

    /// <summary>The player's event 32 went out (02:08's answer).</summary>
    internal void Bind() => Bound = true;

    /// <summary>An accepted hit of the player (role 0) on an enemy.</summary>
    internal bool OnPlayerHit(ClientHitDetail? hit)
    {
        if (_ended)
            return false;
        var power = Scenario.PveDamage.PlayerPowerOf(_gauge.ActionSet, hit);
        var gained = power < 0 ? _gauge.Regenerate(UnknownPowerGain) : GainKeepingRest(power);
        if (gained)
            Gains++;
        return gained;
    }

    /// <summary>Power × maximum × (3 + upgrades) / 3 thousandths onto <see cref="GainMilli"/>; its whole units onto the gauge.</summary>
    private bool GainKeepingRest(int power)
    {
        if (power <= 0 || _gauge.Active || _gauge.Value >= _gauge.Maximum)
            return false;
        _gainMilli += power * _gauge.Maximum * (3 + Math.Clamp(_gauge.MusouUpgrades, 0, 5)) / 3;
        var whole = _gainMilli / 1000;
        _gainMilli -= whole * 1000;
        var gained = _gauge.Regenerate(whole);
        if (_gauge.Value >= _gauge.Maximum)
            _gainMilli = 0;
        return gained;
    }

    internal bool OnPlayerHitTaken(int lifeAfter)
    {
        if (_ended || !TakenHitGains || lifeAfter <= 0)
            return false;
        var gained = _gauge.GainForHit(TakenHitPower, out _);
        if (gained)
            TakenGains++;
        return gained;
    }

    /// <summary>
    /// The player's action report: a Musou motion starts the mirror of the client's spending (<paramref name="started"/>), its end takes
    /// the ticks it ran off the gauge.
    /// </summary>
    internal bool ObserveAction(ClientActionEvent action, out bool started)
    {
        var was = _gauge.Active;
        var ended = _gauge.ObserveAction(action);
        started = !was && _gauge.Active;
        if (ended)
            Spends++;
        return ended;
    }

    /// <summary>Event 28: the client fills its gauge itself; the model is full and holds it, no event 38.</summary>
    internal void OnWithdrawn()
    {
        _gauge.Withdrawn(true);
        _gainMilli = 0;
        _held = _gauge.Value;
        Withdrawals++;
    }

    /// <summary>An approved C2S 28: the client sent it with its gauge full, so the model is full and quiet.</summary>
    internal void Approve()
    {
        if (_gauge.Active)
        {
            var credit = _gauge.DrainCredit;
            _gauge.Withdrawn(true);
            _gauge.DrainCredit = credit;
        }
        else
            _gauge.Regenerate(_gauge.Maximum - _gauge.Value);
        _gainMilli = 0;
        _held = _gauge.Value;
        Approvals++;
    }

    /// <summary>
    /// A full gauge given by the server (an item): full unless the Musou runs, and <paramref name="drainCredit"/> ticks of the next Musou
    /// not drained.
    /// </summary>
    internal void Refill(uint drainCredit = 0)
    {
        if (!_gauge.Active)
        {
            _gauge.Regenerate(_gauge.Maximum - _gauge.Value);
            _gainMilli = 0;
        }
        if (drainCredit > _gauge.DrainCredit)
            _gauge.DrainCredit = drainCredit;
    }

    /// <summary>
    /// Aged Wine (47) in the player's record: the client starts its gauge at min(maximum, 0x2BC) itself, so the model starts full and holds
    /// it (no event 38), before <see cref="Bind"/>.
    /// </summary>
    internal void StartFull()
    {
        _gauge.Regenerate(_gauge.Maximum - _gauge.Value);
        _gainMilli = 0;
        _held = _gauge.Value;
    }

    /// <summary>A server-given rise (the Remedy): refused while the Musou runs, when full or for no amount.</summary>
    internal bool Regenerate(int amount) => !_ended && _gauge.Regenerate(amount);

    internal void RaiseUpgrade(int gain)
    {
        if (gain <= 0)
            return;
        _gauge.RaiseMaximumBy(gain);
        _gauge.AddUpgrade(gain);
        _gauge.MusouUpgrades = Math.Min(5, _gauge.MusouUpgrades + 1);
    }

    /// <summary>The player's return drops the Musou levels.</summary>
    internal void LowerUpgrade(int gain, int levels)
    {
        if (gain <= 0 || levels <= 0)
            return;
        _gauge.RaiseMaximumBy(-gain);
        _gauge.MusouUpgrades = Math.Max(0, _gauge.MusouUpgrades - levels);
    }

    /// <summary>The end of an answer.</summary>
    internal bool Flush(int sequence, bool ended, bool down, List<byte[]> packets)
    {
        if (ended)
            _ended = true;
        if (_ended || !Bound || down || _gauge.Value == _held)
            return false;
        packets.Add(BattleMusouGauge.BuildUpdate(sequence, Role, WireOf(_gauge.Value, _gauge.Maximum)));
        _held = _gauge.Value;
        Updates++;
        return true;
    }

    /// <summary>Event 38's value: 0x2BC for a full gauge (the client keeps its own maximum), else the value, never above 0x2BC.</summary>
    internal static ushort WireOf(ushort value, ushort maximum) =>
        value >= maximum ? BattleMusouGauge.WireMaximum : Math.Min(value, BattleMusouGauge.WireMaximum);

    /// <summary>A short line of the model for the bounded trace.</summary>
    internal string Describe() =>
        $"{_gauge.Value}/{_gauge.Maximum} + {_gainMilli}/1000 (held {_held}, active {_gauge.Active}, gains {Gains} + {TakenGains} taken, events 38 {Updates}, " +
        $"approvals {Approvals}, spends {Spends}, withdrawals {Withdrawals})";
}
