namespace Legacy.Server.Battle.Scenario;

internal static partial class CityQuestCapf
{
    /// <summary>An enemy base of quest 1 whose garrison takes the field.</summary>
    internal readonly record struct TroopsBase(byte Place, byte Type, ushort CentreX, ushort CentreZ, Row[] Garrison, Row[] Ring);

    /// <summary>The player within this many CAPF units of a Troops base's centre brings its garrison out.</summary>
    internal const int GarrisonNear = 75;

    /// <summary>A waiting group within this many CAPF units of the player may send a farther standing group off.</summary>
    internal const int KeepNear = 100;

    /// <summary>A Troops base falls when this many bodies of its garrison fell.</summary>
    internal static int TroopQuota => QuestBaseCapture.Rules[2].Quota;

    /// <summary>The reserve event 8 sets on a Troops base before each event 15 of its garrison.</summary>
    internal const byte TroopReserve = ArenaBattleCodec.TroopBaseReserve;

    /// <summary>Event 6's state of a base taken by team 0 (owner 1), as 545's.</summary>
    internal const byte TakenState = 1;

    /// <summary>Quest 1's four enemy Troops bases (places 1, 3, 6, 7).</summary>
    internal static readonly TroopsBase[] GatheringIronTroopsBases =
    [
        new(1, 2, 275, 75,
        [
            new(503, 181, 255, 55, 4), new(502, 182, 295, 55, 4), new(501, 183, 265, 65, 4), new(500, 181, 285, 65, 4),
            new(499, 182, 265, 85, 4), new(498, 183, 285, 85, 4), new(497, 181, 255, 95, 4), new(496, 182, 295, 95, 4),
        ],
        [
            new(259, 181, 265, 115, 6), new(261, 182, 235, 85, 2), new(262, 181, 285, 115, 2), new(264, 182, 285, 105, 2),
            new(265, 181, 235, 75, 2), new(266, 181, 255, 105, 6), new(267, 183, 245, 105, 0), new(269, 181, 315, 85, 6),
            new(271, 183, 315, 75, 6), new(272, 182, 305, 95, 0), new(274, 181, 235, 65, 2), new(275, 183, 315, 65, 6),
            new(279, 182, 305, 75, 6), new(280, 181, 275, 105, 4), new(290, 181, 235, 95, 1), new(292, 181, 275, 115, 4),
            new(294, 182, 315, 95, 7), new(297, 182, 305, 105, 0), new(301, 183, 245, 115, 0), new(302, 182, 255, 115, 6),
            new(303, 181, 235, 105, 1), new(312, 181, 225, 75, 2), new(323, 182, 225, 85, 2), new(329, 181, 325, 65, 6),
            new(353, 181, 295, 115, 2), new(355, 183, 325, 75, 6), new(366, 181, 305, 115, 0), new(371, 181, 225, 65, 2),
            new(383, 181, 245, 65, 2), new(384, 181, 245, 85, 2), new(385, 183, 305, 65, 6), new(386, 182, 305, 85, 6),
            new(387, 181, 265, 105, 6), new(389, 181, 245, 95, 0), new(391, 182, 245, 75, 2), new(392, 181, 295, 105, 2),
        ]),
        new(3, 2, 275, 175,
        [
            new(494, 181, 255, 155, 4), new(493, 182, 295, 155, 4), new(492, 183, 265, 165, 4), new(491, 181, 285, 165, 4),
            new(490, 182, 265, 185, 4), new(489, 183, 285, 185, 4), new(488, 181, 255, 195, 4), new(487, 182, 295, 195, 4),
        ],
        [
            new(268, 182, 295, 215, 2), new(299, 183, 255, 215, 6), new(300, 182, 245, 195, 4), new(308, 181, 245, 175, 6),
            new(311, 182, 265, 145, 4), new(320, 181, 255, 205, 2), new(330, 183, 255, 225, 2), new(333, 181, 275, 215, 0),
            new(334, 183, 305, 175, 2), new(339, 182, 245, 165, 0), new(341, 181, 265, 225, 0), new(342, 183, 245, 185, 4),
            new(343, 182, 305, 185, 4), new(346, 183, 295, 205, 6), new(348, 181, 275, 205, 0), new(360, 181, 285, 215, 2),
            new(361, 181, 245, 205, 6), new(368, 183, 285, 205, 0), new(370, 181, 265, 205, 0), new(373, 183, 285, 145, 4),
            new(375, 181, 265, 215, 4), new(379, 181, 275, 225, 4), new(381, 183, 245, 215, 0), new(388, 181, 275, 145, 4),
        ]),
        new(6, 2, 125, 225,
        [
            new(485, 181, 105, 205, 4), new(484, 182, 145, 205, 4), new(483, 183, 115, 215, 4), new(482, 181, 135, 215, 4),
            new(481, 182, 115, 235, 4), new(480, 183, 135, 235, 4), new(479, 181, 105, 245, 4), new(478, 182, 145, 245, 4),
        ],
        [
            new(270, 181, 165, 205, 6), new(273, 182, 165, 195, 4), new(281, 183, 125, 195, 2), new(283, 183, 165, 245, 6),
            new(286, 182, 145, 265, 0), new(287, 181, 145, 195, 3), new(288, 182, 155, 205, 4), new(289, 181, 135, 195, 2),
            new(304, 181, 155, 265, 0), new(305, 181, 145, 255, 2), new(306, 183, 155, 255, 0), new(307, 182, 155, 215, 6),
            new(309, 181, 155, 235, 6), new(310, 183, 165, 235, 6), new(315, 182, 185, 215, 6), new(316, 181, 165, 215, 6),
            new(326, 183, 165, 255, 0), new(327, 182, 155, 245, 0), new(328, 181, 165, 265, 0), new(331, 182, 175, 225, 6),
            new(332, 181, 165, 225, 6), new(335, 182, 175, 215, 6), new(345, 181, 175, 235, 6), new(354, 181, 135, 265, 2),
            new(359, 183, 185, 225, 6), new(364, 183, 175, 205, 6), new(367, 181, 185, 205, 6), new(390, 183, 155, 225, 6),
        ]),
        new(7, 2, 225, 275,
        [
            new(476, 181, 205, 255, 4), new(475, 182, 245, 255, 4), new(474, 183, 215, 265, 4), new(473, 181, 235, 265, 4),
            new(472, 182, 215, 285, 4), new(471, 183, 235, 285, 4), new(470, 181, 205, 295, 4), new(469, 182, 245, 295, 4),
        ],
        [
            new(278, 181, 205, 245, 6), new(282, 181, 225, 235, 2), new(298, 181, 245, 225, 0), new(313, 181, 215, 245, 6),
            new(314, 183, 215, 235, 2), new(317, 181, 255, 255, 4), new(318, 183, 225, 245, 2), new(319, 182, 255, 245, 4),
            new(324, 181, 255, 275, 6), new(325, 181, 195, 255, 4), new(336, 181, 195, 265, 2), new(337, 181, 195, 285, 2),
            new(338, 183, 235, 235, 2), new(340, 181, 235, 305, 2), new(344, 181, 185, 235, 6), new(347, 182, 255, 235, 6),
            new(349, 181, 255, 285, 6), new(351, 183, 235, 245, 2), new(362, 183, 225, 305, 2), new(363, 182, 245, 245, 2),
            new(365, 182, 255, 295, 0), new(369, 182, 195, 275, 2), new(374, 182, 255, 265, 6), new(376, 181, 245, 235, 6),
            new(382, 181, 235, 225, 2),
        ]),
    ];

    /// <summary>
    /// What a city row is: an opening squad (base −1), a garrison unit or a squad around a base (its index in
    /// <see cref="GatheringIronTroopsBases"/>).
    /// </summary>
    internal enum Kind : byte { Opening, Garrison, Ring, Officer }

    /// <summary>Every group quest 1 fields, by its object: the row, its kind and its base (−1 for an opening squad).</summary>
    // Lazy: the tables of the two partial files are initialized in no fixed order.
    private static Dictionary<ushort, (Row Row, Kind Kind, int Base)> Units => _units ??= BuildUnits();
    private static Dictionary<ushort, (Row Row, Kind Kind, int Base)>? _units;

    private static Dictionary<ushort, (Row Row, Kind Kind, int Base)> BuildUnits()
    {
        var units = new Dictionary<ushort, (Row, Kind, int)>();
        foreach (var row in GatheringIronOpening)
            units.Add(row.Object, (row, Kind.Opening, -1));
        for (var index = 0; index < GatheringIronTroopsBases.Length; index++)
        {
            foreach (var unit in GatheringIronTroopsBases[index].Garrison)
                units.Add(unit.Object, (unit, Kind.Garrison, index));
            foreach (var squad in GatheringIronTroopsBases[index].Ring)
                units.Add(squad.Object, (squad, Kind.Ring, index));
        }
        return units;
    }
}
