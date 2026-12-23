namespace Legacy.Server.Battle;

internal sealed partial class BattleMusouGauge
{
    private int _chargeRate;

    public bool ChargeTickAt(DateTimeOffset now, int perSecond)
    {
        if (_chargeSince is not { } since)
            return false;
        if (Active || Value >= Maximum)
        {
            StopCharge();
            return false;
        }
        if (perSecond != _chargeRate)
        {
            if (_chargeRate != 0 && _chargeGranted > 0)
                (_chargeSince, _chargeGranted, since) = (now, 0, now);
            _chargeRate = perSecond;
        }
        var due = (int)Math.Floor((now - since).TotalSeconds * perSecond);
        var delta = due - _chargeGranted;
        if (delta <= 0)
            return false;
        _chargeGranted = due;
        Value = (ushort)Math.Min(Maximum, Value + delta);
        if (Value >= Maximum)
            StopCharge();
        return true;
    }
}
