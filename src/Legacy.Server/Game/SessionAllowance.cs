using System.Runtime.CompilerServices;

namespace Legacy.Server.Game;

/// <summary>The requests of one kind a connection may make in a window.</summary>
internal sealed class SessionAllowance(int count, int windowMilliseconds)
{
    private sealed class Allowance
    {
        public bool Started;
        public long Stamp;
        public long Units;
    }

    private readonly ConditionalWeakTable<GameSessionContext, Allowance> _allowances = new();

    public bool Admit(GameSessionContext session, long now)
    {
        var allowance = _allowances.GetValue(session, static _ => new Allowance());
        lock (allowance)
        {
            var full = (long)count * windowMilliseconds;
            allowance.Units = allowance.Started ? Math.Min(full, allowance.Units + Math.Max(0, now - allowance.Stamp) * count) : full;
            allowance.Started = true;
            allowance.Stamp = now;
            if (allowance.Units < windowMilliseconds)
                return false;
            allowance.Units -= windowMilliseconds;
            return true;
        }
    }
}
