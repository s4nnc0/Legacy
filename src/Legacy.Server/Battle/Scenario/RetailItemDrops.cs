namespace Legacy.Server.Battle.Scenario;

/// <summary>What a fallen NPC drops in a PvE battle under <see cref="Configuration.ProgressionTestingRule.Retail"/>.</summary>
internal static class RetailItemDrops
{
    internal const int CaptainRoll = 30, CaptainFlasks = 25, CaptainBuns = 1;

    internal const byte FlaskKind = 20;

    /// <summary>Kind 18 (class 1): 50 Life on the client's own meter.</summary>
    internal const byte BunKind = 18;

    /// <summary>Kind 5 (class 5) the weapon chest, kind 1 (class 4) the gear chest: the client never removes them.</summary>
    internal const byte WeaponChestKind = 5, GearChestKind = 1;

    /// <summary>A field officer's two meat buns, ±40 action units apart along x.</summary>
    internal const int OfficerBuns = 2, BunSpread = 40;

    /// <summary>The Life of a meat bun on the client's meter of the player.</summary>
    internal const int BunLife = 50;

    /// <summary>
    /// The prototype type of a squad (LoadData/0002/00000004.bin: 181, 183, 197, 198 of CAPF 741 are type 8, the officers 3).
    /// </summary>
    internal const byte SquadPrototypeType = 8;

    /// <summary>The kind of one captain's roll (0..<see cref="CaptainRoll"/> − 1): 20, 18 or 0 (nothing).</summary>
    internal static byte CaptainKind(int roll)
    {
        if (roll is < 0 or >= CaptainRoll)
            throw new ArgumentOutOfRangeException(nameof(roll), roll, $"A captain's roll is 0..{CaptainRoll - 1}.");
        return roll < CaptainFlasks ? FlaskKind : roll < CaptainFlasks + CaptainBuns ? BunKind : (byte)0;
    }

    /// <summary>Whether a fallen body is a squad's captain: the leader of a group of prototype type 8 that belongs to no base.</summary>
    internal static bool IsSquadCaptain(bool leader, byte prototypeType, int baseIndex) =>
        leader && prototypeType == SquadPrototypeType && baseIndex < 0;

    /// <summary>The kinds a PvE fall may drop under retail: 1, 5, 18 and 20.</summary>
    internal static bool IsDropKind(byte kind) => kind is GearChestKind or WeaponChestKind or BunKind or FlaskKind;

    internal static IReadOnlyList<string> ArenaDropRules => ["captainDrop", "officerDrop", "supplyDrop", "crates"];

    /// <summary>
    /// The start's WARN under retail when the configuration names one of <see cref="ArenaDropRules"/> (<paramref name="named"/>: its
    /// <c>testing</c> keys, without regard to case).
    /// </summary>
    internal static string? ArenaRulesLine(IReadOnlySet<string> named)
    {
        ArgumentNullException.ThrowIfNull(named);
        var given = new List<string>();
        foreach (var rule in ArenaDropRules)
            if (named.Contains(rule))
                given.Add("testing." + rule);
        return given.Count == 0 ? null
            : $"Progression retail: {string.Join(", ", given)} rule the Arena's NPC drops only; the quest and Campaign battles drop by the retail " +
              $"table (a captain {CaptainFlasks} flasks / {CaptainBuns} meat bun / {CaptainRoll - CaptainFlasks - CaptainBuns} nothing of {CaptainRoll}, a field officer two meat buns or its chest).";
    }

    /// <summary>A chest (kinds 1..14, classes 4..6): sent with the lasting flag 1 and never removed by the server.</summary>
    internal static bool IsChest(byte kind) => kind is >= 1 and <= 14;
}
