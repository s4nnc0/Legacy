namespace Legacy.Server.Battle;

public sealed partial class ArenaNpcField
{
    /// <summary>The Life of the role in slot <paramref name="slot"/>, 0 for a slot outside the table.</summary>
    internal ushort HealthAt(int slot) => slot >= 0 && slot < _health.Length ? _health[slot] : (ushort)0;
}
