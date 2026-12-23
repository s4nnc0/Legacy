using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    private static LieutenantKillTestingRule _lieutenantKillRule = LieutenantKillTestingRule.Bare;

    /// <summary>The rule of every match created afterwards (set once at start).</summary>
    public static void UseLieutenantKillRule(LieutenantKillTestingRule rule) => _lieutenantKillRule = rule;

    public static LieutenantKillTestingRule LieutenantKillRule => _lieutenantKillRule;

    private const int LieutenantKillLines = 100;

    private readonly LieutenantKillTestingRule _lieutenantKills = _lieutenantKillRule;
    private int _lieutenantKillTrace;

    /// <summary>A lieutenant's hit felled an NPC: its drop under drops.</summary>
    private void LieutenantKillDrop(ArenaNpcField.NpcFall? fallen, ushort role, DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        if (_lieutenantKills != LieutenantKillTestingRule.Drops || fallen is null)
            return;
        var (kind, buns, held) = Drop(fallen, role, now, outbound);
        if ((kind != 0 || buns > 0) && _lieutenantKillTrace++ < LieutenantKillLines)
            AuthorityLine($"lieutenant kill drop: role {role} object {fallen.Source.ObjectId} ({fallen.Source.Role}" +
                $"{(fallen.Leader ? ", leader" : "")}{(fallen.Source.Base >= 0 ? $", base {fallen.Source.Base}" : "")}): " +
                $"{(kind != 0 ? $"kind {kind}" : $"{buns} bun(s)")}, {(held ? "held for the corpse" : "sent")}.");
    }
}
