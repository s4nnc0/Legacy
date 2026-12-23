namespace Legacy.Server.Battle;

/// <summary>The NPC numbering one match runs under (testing.npcViews, decided once when the match is built).</summary>
public enum NpcViewsPhase
{
    /// <summary>Every client is sent the same NPC roles 8..127 and every seat holds every group.</summary>
    Shared,

    /// <summary>As <see cref="Shared"/> on the wire, byte for byte; each Battle connection's guard only counts.</summary>
    Watch,

    /// <summary>Every seat holds every group, each seat under its own permutation of the roles 8..119.</summary>
    Permuted,

    /// <summary>As <see cref="Permuted"/>, with the world's own NPC ids above 127.</summary>
    Shifted,

    /// <summary>
    /// Each seat holds only the groups of its own view (near its player), each under the seat's own roles; a group no seat holds has no
    /// roles and no AI on any client.
    /// </summary>
    Wide,
}
