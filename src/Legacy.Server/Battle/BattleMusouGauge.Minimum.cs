namespace Legacy.Server.Battle;

internal sealed partial class BattleMusouGauge
{
    /// <summary>As <see cref="GainForHit"/>, but a known positive power earns at least 1.</summary>
    public bool GainForHitAtLeastOne(int power, out int gain)
    {
        gain = power < 0 ? HitGain : power == 0 ? 0 : Math.Max(1, BattleMusouPower.Gain(power, Maximum, MusouUpgrades));
        if (Active || Value >= Maximum || gain <= 0)
            return false;
        Value = (ushort)Math.Min(Maximum, Value + gain);
        return true;
    }
}
