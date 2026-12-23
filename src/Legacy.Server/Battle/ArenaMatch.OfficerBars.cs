using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

/// <summary>The Life the clients are sent for an NPC role (<see cref="OfficerLifeBars"/>).</summary>
public sealed partial class ArenaMatch
{
    private IReadOnlySet<ushort>? _shortBars;

    /// <summary>The prototypes whose world record this battle was launched with the short bar (fixed at the launch).</summary>
    private IReadOnlySet<ushort> ShortBars => _shortBars ??= NoteShortBars(OfficerLifeBars.ShortFor(Rules));

    private IReadOnlySet<ushort> NoteShortBars(IReadOnlySet<ushort> prototypes)
    {
        if (prototypes.Count > 0)
            ConsoleLog.Info($"Arena match {Id}: short officer bars for prototypes [{string.Join(", ", prototypes.Order())}]: client " +
                $"maximum {OfficerLifeBars.ClientMaximum(true)} for a leader, {OfficerLifeBars.ClientMaximum(false)} for a member; " +
                "the server's Life is sent in proportion.");
        return prototypes;
    }

    private ushort ShownLife(ushort role, ushort remaining)
    {
        if (_npcs.SourceOfRole(role) is not { } source)
            return remaining;
        if (ShortBars.Count == 0 || !ShortBars.Contains(source.Prototype))
            return ProportionalLife(role, source, remaining);
        return OfficerLifeBars.Shown(remaining, _npcs.MaximumOf(role), OfficerLifeBars.ClientMaximum(_npcs.IsClientLeader(role)));
    }
}
