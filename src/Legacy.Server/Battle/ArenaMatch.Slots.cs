using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    private static NpcSlotTestingRule _slotRule = NpcSlotTestingRule.Trust;

    public static void UseNpcSlotRule(NpcSlotTestingRule rule) => _slotRule = rule;

    public static NpcSlotTestingRule NpcSlotRule => _slotRule;

    private readonly NpcSlotTestingRule _slots = _slotRule;
    private int _ghostTrace;

    /// <summary>The groups of a step that the field still holds under their own leader role.</summary>
    private IReadOnlyList<ArenaNpcGroup> WithoutGhosts(IReadOnlyList<ArenaNpcGroup> spawned)
    {
        if (spawned.Count == 0 || spawned.All(group => _npcs.ObjectOf(group.LeaderRole) == group.Object.ObjectId))
            return spawned;
        var kept = spawned.Where(group => _npcs.ObjectOf(group.LeaderRole) == group.Object.ObjectId).ToList();
        if (_ghostTrace++ < 20)
            AuthorityLine($"{LegacyPrefix}{spawned.Count - kept.Count} group(s) came and left in one step; their event 29 " +
                $"is not sent [{string.Join(", ", spawned.Except(kept).Select(group => group.Object.ObjectId))}].");
        return kept;
    }

    /// <summary>Event 33 for every role of the group, in one packet, for the event 29 that follows it.</summary>
    public static byte[] ClearSlots(int sequence, CampaignNpcGroup group)
    {
        var events = new ArenaBattleCodec.Events();
        foreach (var role in group.SubordinateRoles.Append(group.LeaderRole))
            events.Add((33, 7), (role, 7));
        return events.Build(sequence);
    }

    /// <summary>The teams of the present players, in the order of <see cref="PlayerPlaces"/>.</summary>
    private List<int> PlayerTeams() => Participants.Where(item => !_gone[item.Index]).Select(item => item.Team).ToList();

    /// <summary>
    /// A step's event 33s for one seat: one packet a role, or packed under <see cref="NpcStreamingTestingRule.Garrison"/>.
    /// </summary>
    private List<byte[]> RetirePackets(int participant, int sequence, IReadOnlyList<ushort> retired)
    {
        var roles = ViewOf(participant).Retire(retired);
        return _npcs.PacksRetires
            ? [.. ArenaNpcField.PackedRetires(sequence, roles)]
            : [.. roles.Select(role => CampaignBattleCodec.BuildRetire(sequence, role))];
    }

    /// <summary>A streamed group's event 29, after its cleared records when the rule asks for it.</summary>
    private IEnumerable<byte[]> StreamedGroup(int sequence, CampaignNpcGroup group) =>
        _slots == NpcSlotTestingRule.Clear
            ? [ClearSlots(sequence, group), CampaignBattleCodec.BuildNpcGroup(sequence, group)]
            : [CampaignBattleCodec.BuildNpcGroup(sequence, group)];
}
