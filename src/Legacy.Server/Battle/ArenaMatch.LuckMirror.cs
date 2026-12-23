namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    /// <summary>The values a draw takes: 0..25 without 20 (types 15..40 without 35, the class-21 advance itself).</summary>
    public const int LuckValues = 25;

    private readonly byte[] _selector = UnsetSelectors(Views);

    private readonly byte[] _seenSelector = UnsetSelectors(Views * Views);

    private readonly DateTimeOffset[] _seenAdvanceUntil = new DateTimeOffset[Views * Views];

    /// <summary>The draw of one value, 0 ≤ result &lt; bound.</summary>
    internal Func<int, int> LuckRoll { get; set; } = bound => Random.Shared.Next(bound);

    private static byte[] UnsetSelectors(int count)
    {
        var selectors = new byte[count];
        Array.Fill(selectors, FlaskRingMirror.AdvanceSelectorUnset);
        return selectors;
    }

    /// <summary>The value of draw k (0..24): k below 20, k + 1 from 20 (20 + 15 = 35 is the class-21 advance itself).</summary>
    internal static byte DrawValue(int k) => (byte)(k < 20 ? k : k + 1);

    private static bool IsClassTwentyOneHolder(ArenaParticipant player) =>
        CampaignFlaskRing.ClassOf(player.WeaponId) == FlaskRingMirror.ClassTwentyOneAdvance - 0xE &&
        !BattleItemElements.IsSpiritOrSoul(player.Loadout?.SpecialItemId ?? 0);

    private bool ClassTwentyOneSeenBy(int viewer, DateTimeOffset now)
    {
        foreach (var other in Participants)
            if (other.Index is >= 0 and < Views && now < _seenAdvanceUntil[View(viewer, other.Index)] && IsClassTwentyOneHolder(other))
                return true;
        return false;
    }

    /// <summary>
    /// What the viewer's client resolves for the owner's ring at its count: at the owner's own press from the server's ring, otherwise from
    /// the viewer's copy.
    /// </summary>
    private byte LuckTypeAtCount(int viewer, int owner, ArenaParticipant player, bool own = false)
    {
        var at = View(viewer, owner);
        return FlaskRingMirror.TypeAtCount(new FlaskRingState(CampaignFlaskRing.LayoutOf(player.WeaponId),
            own ? _flasks[owner] : _seenFlasks[at], own ? _flaskColour[owner] : _seenColour[at],
            own ? _attackLevel[owner] : _seenCombo[at], TemperOf(owner), Rules.Mode, ArenaBattleCodec.ConfrontMeleeType, 0,
            ConfigurationFlags, player.Loadout?.SpecialItemId ?? 0, _seenSelector[at], ClassTwentyOneSeenBy(viewer, _clock())));
    }

    /// <summary>The viewer's bootstrap.</summary>
    private void SeedLuckViews(int viewer)
    {
        for (var owner = 0; owner < Views; owner++)
        {
            _seenSelector[View(viewer, owner)] = FlaskRingMirror.AdvanceSelectorUnset;
            _seenAdvanceUntil[View(viewer, owner)] = default;
        }
    }
}
