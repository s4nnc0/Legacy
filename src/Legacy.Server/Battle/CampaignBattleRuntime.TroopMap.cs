namespace Legacy.Server.Battle;

/// <summary>testing.troopReturn firstShown in a Campaign battle: the dot of a troop formation that comes back.</summary>
internal sealed partial class CampaignBattleRuntime
{
    /// <summary>The returned formations told in one step (once a second); the others wait for the next step.</summary>
    internal const int ShownPerStep = 16;

    /// <summary>A soldier's fall under firstShown: its record is the client's to release until a group takes the role.</summary>
    private void NoteFallen(Group group, byte role)
    {
        if (group.IsSoldier)
            _majorFell[role] = (group, _now);
    }

    /// <summary>The formations that came back and are not told yet; they take the field only afterwards (<see cref="Waits"/>).</summary>
    private void ShowReturned(int sequence, List<byte[]> packets)
    {
        var told = 0;
        foreach (var group in _groups)
        {
            if (!group.NeedsRearm || group.Defeated)
                continue;
            if (++told > ShownPerStep)
                return;
            group.NeedsRearm = false;
            for (var role = (int)CampaignNpcPlanner.FirstNpcRole; role < _majorFell.Length; role++)
            {
                if (_majorFell[role].Group != group)
                    continue;
                _majorFell[role] = default;
                packets.Add(CampaignBattleCodec.BuildRetire(sequence, (byte)role));
                if (_roleFreeAt[role] < _now + RoleQuarantine)
                    _roleFreeAt[role] = _now + RoleQuarantine;
            }
            packets.Add(ArenaNpcField.CampaignRearm(sequence, group.Source.ObjectId, group.Source.Base));
        }
    }

    /// <summary>
    /// Whether a returned formation still waits for its event 15 (<see cref="ShownPerStep"/>): no event 29 goes before it.
    /// </summary>
    private static bool Waits(Group group) => ArenaNpcField.CampaignShown && group.NeedsRearm;
}
