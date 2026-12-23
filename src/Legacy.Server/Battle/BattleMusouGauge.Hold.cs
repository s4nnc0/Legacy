namespace Legacy.Server.Battle;

internal sealed partial class BattleMusouGauge
{
    public void HoldCharge(DateTimeOffset now)
    {
        if (_chargeSince is not null)
            (_chargeSince, _chargeGranted) = (now, 0);
    }
}
