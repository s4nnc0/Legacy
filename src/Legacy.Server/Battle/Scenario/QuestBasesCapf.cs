namespace Legacy.Server.Battle.Scenario;

/// <summary>The authored objects and the base of quest 545's battle ("Base Fundamentals", mode 9, map 17, 10:00).</summary>
internal static class QuestBasesCapf
{
    /// <summary>The CAPF entry of quest 545.</summary>
    internal const int Entry = 545 + 0xA7;

    /// <summary>The player: object 3, prototype 230, at (165, 125), heading 6 (participant 0 of team 0).</summary>
    internal static readonly QuestBattleCapf.Row Player = new(3, 230, 165, 125, 6);

    /// <summary>The ruler: object 2, prototype 10, at (225, 5), heading 2, byte 18 = 1 (he takes the field to speak).</summary>
    internal static readonly QuestBattleCapf.Row Ruler = new(2, 10, 225, 5, 2);

    /// <summary>The officer on the field from the start (byte 18 = 0): object 516, prototype 42, at (165, 115), heading 4.</summary>
    internal static readonly QuestBattleCapf.Row FirstOfficer = new(516, 42, 165, 115, 4);

    /// <summary>The officers of byte 18 = 1 (prototypes 43..49), in the CAPF's order.</summary>
    internal static readonly QuestBattleCapf.Row[] Officers =
    [
        new(517, 43, 165, 135, 6), new(518, 44, 155, 125, 2), new(519, 45, 175, 125, 6), new(520, 46, 185, 145, 1),
        new(521, 47, 125, 165, 6), new(522, 48, 85, 105, 0), new(523, 49, 85, 125, 2),
    ];

    /// <summary>The thirty squads of byte 18 = 1, in the CAPF's order.</summary>
    internal static readonly QuestBattleCapf.Row[] Squads =
    [
        new(524, 181, 95, 85, 5), new(525, 181, 155, 105, 6), new(526, 181, 135, 175, 2), new(527, 181, 165, 165, 0),
        new(528, 181, 135, 165, 4), new(529, 181, 165, 105, 6), new(530, 181, 115, 95, 2), new(531, 181, 95, 155, 2),
        new(532, 181, 185, 105, 6), new(533, 181, 65, 125, 5), new(534, 181, 155, 175, 6), new(535, 181, 115, 155, 2),
        new(536, 181, 105, 75, 0), new(537, 181, 135, 155, 4), new(538, 183, 95, 135, 6), new(539, 183, 135, 85, 0),
        new(540, 183, 85, 85, 6), new(541, 183, 185, 115, 4), new(542, 183, 115, 165, 6), new(543, 183, 175, 165, 6),
        new(544, 183, 105, 165, 4), new(545, 183, 135, 75, 0), new(546, 183, 85, 95, 2), new(547, 183, 175, 155, 4),
        new(548, 183, 115, 85, 6), new(549, 183, 165, 145, 6), new(550, 197, 125, 175, 4), new(551, 197, 165, 175, 0),
        new(552, 197, 65, 135, 2), new(553, 182, 145, 165, 4),
    ];

    /// <summary>The base's index in the battle.</summary>
    internal const byte BaseIndex = 0;

    /// <summary>The base's cell (LoadData/4002/0200.bin entry 712: CellX 2, CellZ 2).</summary>
    internal const int BaseCellX = 2, BaseCellZ = 2;

    /// <summary>The base's centre in CAPF units.</summary>
    internal const int BaseCentreX = BaseCellX * 50 + 25, BaseCentreZ = BaseCellZ * 50 + 25;

    /// <summary>The base's walls in CAPF units: its cell, 100..150 on both axes.</summary>
    internal static bool InsideWalls(int x, int z) => x is >= BaseCellX * 50 and <= BaseCellX * 50 + 50 && z is >= BaseCellZ * 50 and <= BaseCellZ * 50 + 50;

    /// <summary>
    /// The base in the bootstrap's world: owner 1 (team 0's, objects 0..255), the Wind attribute 4, type 1 (a captain base), the flag 0.
    /// </summary>
    internal const byte StartOwner = 1, Element = 4, Type = 1;

    /// <summary>Event 6's states: 1 team 0, 3 the neutrals (the team of CAPF 712's enemies, objects 512..767).</summary>
    internal const byte OwnState = 1, EnemyState = 3;

    /// <summary>The top of the neutrals' range: the garrison takes the highest free objects below it.</summary>
    internal const ushort NeutralTop = 767;

    /// <summary>
    /// The captain base's garrison for the neutrals at the capture of #14: unit 0 the commander, units 1..4 the captains.
    /// </summary>
    internal static readonly (QuestBattleCapf.Row Row, bool Captain)[] Garrison =
    [
        (new(767, 166, 125, 125, 4), false),
        (new(766, 168, 105, 105, 4), true), (new(765, 168, 145, 105, 4), true), (new(764, 168, 105, 145, 4), true), (new(763, 168, 145, 145, 4), true),
        (new(762, 172, 125, 115, 4), false), (new(761, 181, 115, 125, 4), false), (new(760, 172, 135, 125, 4), false), (new(759, 181, 125, 135, 4), false),
    ];

    /// <summary>The CAPF row of a fielded object of 545 (the squads, the officers, the garrison); false for another.</summary>
    internal static bool TryRow(ushort authoredObject, out QuestBattleCapf.Row row)
    {
        foreach (var item in Squads.Concat(Officers).Append(FirstOfficer).Concat(Garrison.Select(unit => unit.Row)))
            if (item.Object == authoredObject)
            {
                row = item;
                return true;
            }
        row = Player;
        return false;
    }
}
