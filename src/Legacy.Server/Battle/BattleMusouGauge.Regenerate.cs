namespace Legacy.Server.Battle;

internal sealed partial class BattleMusouGauge
{
    /// <summary>A server-given refill: refused while the Musou runs, when full or for no amount.</summary>
    public bool Regenerate(int amount)
    {
        if (Active || Value >= Maximum || amount <= 0)
            return false;
        Value = (ushort)Math.Min(Maximum, Value + amount);
        return true;
    }
}
