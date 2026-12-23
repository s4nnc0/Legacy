using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    private int _damagePlayerTrace;
    private const int DamagePlayerTraceLines = 200;

    /// <summary>A damage line on a player is still written.</summary>
    private bool PlayerDamageTraced => _damagePlayerTrace < DamagePlayerTraceLines;

    /// <summary>The damage lines written so far: on NPCs and on players.</summary>
    internal (int Npc, int Player) DamageLinesOf() { lock (_gate) return (_damageTrace, _damagePlayerTrace); }

    private void TracePlayerDamage(string message)
    {
        if (_damagePlayerTrace++ < DamagePlayerTraceLines)
            ConsoleLog.Info($"Arena match {Id}: damage {message}.");
    }
}
