using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

/// <summary>Every client's own copy of every participant's flask ring.</summary>
public sealed partial class ArenaMatch
{
    private const int Views = ArenaBattleCodec.RoleCount;
    private readonly byte[] _seenFlasks = new byte[Views * Views];
    private readonly byte[] _seenColour = new byte[Views * Views];
    private readonly byte[] _seenCombo = new byte[Views * Views];
    private int _ringSkips;

    private static int View(int viewer, int owner) => viewer * Views + owner;

    /// <summary>
    /// The viewer's bootstrap: every participant's ring as that client builds it (called by <see cref="SeedStartItems"/>).
    /// </summary>
    private void SeedRingViews(int viewer)
    {
        if (viewer is < 0 or >= Views)
            return;
        if (LuckRandom) SeedLuckViews(viewer);
        foreach (var owner in Participants)
        {
            if (owner.Index is < 0 or >= Views)
                continue;
            var (flasks, comboOne, _) = BattleStartItems.Of(owner.Loadout?.SpecialItemId ?? 0);
            var combo = StartingUpgradeLevel(StartingTemperMode);
            if (comboOne)
                combo = Math.Max(combo, 1);
            var at = View(viewer, owner.Index);
            _seenFlasks[at] = (byte)flasks;
            _seenColour[at] = 0;
            _seenCombo[at] = (byte)combo;
        }
    }

    /// <summary>A flask pickup of <paramref name="owner"/> reached the viewer's client.</summary>
    private void SeePickup(int viewer, int owner, int colour)
    {
        if (viewer is < 0 or >= Views || owner is < 0 or >= Views)
            return;
        var at = View(viewer, owner);
        _seenFlasks[at] = (byte)Math.Min(CampaignFlaskRing.MaximumFlasks, _seenFlasks[at] + 1);
        _seenColour[at] = (byte)colour;
    }

    /// <summary>What the viewer's client resolves for the owner's ring now.</summary>
    private byte ViewedType(int viewer, int owner, ArenaParticipant player, bool classTwentyOne)
    {
        if (LuckRandom) return LuckTypeAtCount(viewer, owner, player);
        var at = View(viewer, owner);
        return FlaskRingMirror.TypeAtCount(new FlaskRingState(CampaignFlaskRing.LayoutOf(player.WeaponId), _seenFlasks[at],
            _seenColour[at], _seenCombo[at], TemperOf(owner), Rules.Mode, ArenaBattleCodec.ConfrontMeleeType, 0,
            ConfigurationFlags, player.Loadout?.SpecialItemId ?? 0, FlaskRingMirror.AdvanceSelectorUnset, classTwentyOne));
    }

    /// <summary>
    /// Event 1 of <paramref name="owner"/>'s upgrade to every populated seat whose client resolves the same type; the viewer's copy is
    /// emptied as the client empties it.
    /// </summary>
    private void SendFlaskUpgrade(int owner, ArenaParticipant player, byte type, Dictionary<long, List<byte[]>> outbound)
    {
        if (LuckRandom) { SendLuckUpgrade(owner, player, type, outbound); return; }
        var classTwentyOne = ClassTwentyOneRunning();
        foreach (var seat in PopulatedSeats(-1))
        {
            var viewer = seat.Participant;
            if (viewer is < 0 or >= Views || owner is < 0 or >= Views)
                continue;
            var seen = ViewedType(viewer, owner, player, classTwentyOne);
            if (seen != type)
            {
                if (_ringSkips++ < 30)
                    AuthorityLine($"flask upgrade of p{owner} type {type} not sent to p{viewer}: its client holds " +
                        $"{_seenFlasks[View(viewer, owner)]} flask(s), combo {_seenCombo[View(viewer, owner)]} and resolves type {seen}");
                continue;
            }
            Queue(outbound, viewer, [CampaignBattleCodec.BuildFlaskUpgrade(seat.Sequence, (byte)owner, type)]);
            var at = View(viewer, owner);
            _seenFlasks[at] = 0;
            if (type == 7)
                _seenCombo[at] = (byte)Math.Min(3, _seenCombo[at] + 1);
        }
    }

    private bool ClassTwentyOneRunning()
    {
        var now = _clock();
        foreach (var other in Participants)
            if (now < _advanceUntil[other.Index] &&
                CampaignFlaskRing.ClassOf(other.WeaponId) == FlaskRingMirror.ClassTwentyOneAdvance - 0xE &&
                !BattleItemElements.IsSpiritOrSoul(other.Loadout?.SpecialItemId ?? 0))
                return true;
        return false;
    }

    public int RingSkips { get { lock (_gate) return _ringSkips; } }

    internal bool ClassTwentyOneAdvanceRunning { get { lock (_gate) return ClassTwentyOneRunning(); } }
}
