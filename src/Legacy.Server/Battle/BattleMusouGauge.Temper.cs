namespace Legacy.Server.Battle;

internal sealed partial class BattleMusouGauge
{
    /// <summary>
    /// A Musou temper level changes the maximum by level × the weapon record's gain; a smaller maximum also cuts the gauge.
    /// </summary>
    public void RaiseMaximumBy(int delta)
    {
        if (delta == 0)
            return;
        Maximum = (ushort)Math.Clamp(Maximum + delta, 1, WireMaximum);
        if (Value > Maximum)
            Value = Maximum;
    }

    /// <summary>The gauge a Musou level adds: the gain, at most the new maximum and 700.</summary>
    public void AddUpgrade(int gain)
    {
        if (gain <= 0)
            return;
        Value = (ushort)Math.Min(Math.Min(Value + gain, Maximum), WireMaximum);
    }
}
