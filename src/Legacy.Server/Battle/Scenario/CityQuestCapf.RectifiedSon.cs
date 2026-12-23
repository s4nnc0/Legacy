namespace Legacy.Server.Battle.Scenario;

/// <summary>Quest 7's layout, Rectified Son.</summary>
internal static partial class CityQuestCapf
{
    /// <summary>Quest 7's player: CAPF 174's object 97, prototype 230, at (345, 75), heading 6.</summary>
    internal static readonly Row RectifiedSonPlayer = new(97, 230, 345, 75, 6);

    /// <summary>The five officers in their object order (259..263, prototypes 30..34).</summary>
    internal static readonly Row[] RectifiedSonOfficers =
    [
        new(259, 30, 175, 225, 3), new(260, 31, 95, 285, 2), new(261, 32, 225, 165, 1), new(262, 33, 125, 125, 2), new(263, 34, 225, 75, 2),
    ];

    /// <summary>The 88 squads of team 1 with byte 18 = 0, in CAPF order.</summary>
    internal static readonly Row[] RectifiedSonOpening =
    [
        new(265, 172, 65, 125, 2), new(266, 172, 105, 275, 0), new(267, 172, 175, 235, 3), new(268, 173, 115, 175, 3),
        new(269, 172, 195, 185, 3), new(270, 172, 225, 175, 3), new(271, 172, 125, 115, 3), new(272, 172, 135, 265, 2),
        new(273, 192, 145, 275, 2), new(274, 192, 145, 255, 2), new(275, 192, 165, 225, 2), new(276, 192, 235, 175, 2),
        new(277, 192, 235, 155, 2), new(278, 192, 235, 65, 4), new(279, 192, 235, 85, 0), new(280, 193, 75, 115, 2),
        new(281, 172, 85, 125, 2), new(282, 196, 315, 55, 4), new(283, 196, 125, 325, 3), new(284, 196, 125, 265, 3),
        new(285, 181, 125, 135, 4), new(286, 183, 115, 115, 4), new(287, 182, 135, 125, 4), new(288, 191, 115, 125, 4),
        new(289, 181, 155, 145, 3), new(290, 183, 185, 135, 2), new(291, 182, 85, 285, 1), new(292, 191, 95, 135, 2),
        new(293, 181, 115, 355, 3), new(294, 183, 125, 355, 3), new(295, 182, 85, 295, 1), new(296, 191, 135, 105, 4),
        new(297, 181, 145, 315, 3), new(298, 183, 155, 335, 3), new(299, 182, 165, 335, 3), new(300, 185, 175, 215, 2),
        new(301, 181, 325, 85, 2), new(302, 183, 325, 65, 2), new(303, 182, 335, 95, 1), new(304, 185, 305, 75, 2),
        new(305, 181, 175, 75, 2), new(306, 183, 165, 195, 2), new(307, 182, 155, 155, 2), new(308, 185, 165, 115, 4),
        new(309, 181, 175, 125, 4), new(310, 183, 165, 145, 3), new(311, 182, 155, 125, 4), new(312, 191, 125, 185, 2),
        new(313, 181, 215, 75, 2), new(314, 183, 155, 85, 2), new(315, 182, 225, 65, 4), new(316, 191, 165, 165, 2),
        new(317, 181, 235, 165, 0), new(318, 183, 65, 335, 0), new(319, 182, 165, 235, 2), new(320, 191, 115, 165, 2),
        new(321, 190, 155, 195, 2), new(322, 183, 175, 155, 3), new(323, 182, 135, 175, 3), new(324, 185, 105, 115, 3),
        new(325, 181, 215, 165, 2), new(326, 183, 165, 215, 2), new(327, 182, 135, 185, 3), new(328, 185, 155, 175, 3),
        new(329, 181, 225, 85, 2), new(330, 183, 115, 185, 2), new(331, 182, 165, 135, 3), new(332, 185, 315, 75, 2),
        new(333, 181, 335, 65, 3), new(334, 183, 335, 85, 0), new(335, 182, 145, 265, 3), new(336, 183, 125, 365, 3),
        new(337, 182, 225, 155, 3), new(338, 183, 115, 275, 0), new(339, 183, 185, 225, 3), new(340, 182, 155, 205, 3),
        new(341, 185, 195, 215, 3), new(342, 182, 185, 205, 3), new(343, 182, 155, 185, 3), new(344, 181, 135, 165, 3),
        new(345, 183, 145, 185, 3), new(346, 182, 185, 165, 3), new(347, 181, 165, 185, 3), new(348, 182, 215, 175, 3),
        new(349, 181, 165, 105, 3), new(350, 182, 185, 145, 3), new(351, 181, 215, 155, 2), new(352, 182, 215, 205, 3)
    ];

    /// <summary>
    /// The bases of 174 whose garrisons come out (places 0, 1, 6 of owner 2), the members in the client's order, the commander excluded.
    /// </summary>
    internal static readonly TroopsBase[] RectifiedSonTroopsBases =
    [
        new(0, 5, 75, 75,
        [
            new(510, 40, 65, 75, 4), new(509, 41, 85, 75, 4), new(508, 166, 65, 65, 4), new(507, 166, 85, 65, 4),
            new(506, 166, 65, 85, 4), new(505, 166, 85, 85, 4)
        ], []),
        new(1, 1, 275, 75,
        [
            new(503, 168, 255, 55, 4), new(502, 168, 295, 55, 4), new(501, 168, 255, 95, 4), new(500, 168, 295, 95, 4),
            new(499, 172, 275, 65, 4), new(498, 181, 265, 75, 4), new(497, 172, 285, 75, 4), new(496, 181, 275, 85, 4)
        ], []),
        new(6, 2, 125, 225,
        [
            new(494, 181, 105, 205, 4), new(493, 182, 145, 205, 4), new(492, 183, 115, 215, 4), new(491, 181, 135, 215, 4),
            new(490, 182, 115, 235, 4), new(489, 183, 135, 235, 4), new(488, 181, 105, 245, 4), new(487, 182, 145, 245, 4)
        ], []),
    ];

    /// <summary>Quest 7's eleven bases in the 02:06 world (0x155 + 4 i): owner, attribute 0, type, from 0200.bin entry 174.</summary>
    internal static readonly QuestBattleBases.Base[] RectifiedSonBases =
    [
        new(2, 0, 5), new(2, 0, 1), new(3, 0, 0), new(3, 0, 0), new(1, 0, 1), new(1, 0, 5),
        new(2, 0, 2), new(3, 0, 0), new(1, 0, 1), new(3, 0, 0), new(3, 0, 2),
    ];

    /// <summary>
    /// CAPF 174's rows of byte 18 = 1 (team 0's 0..7 and 99..104, team 1's 256..258, 264, 353..360, team 2's 512..515) and the companion
    /// 98.
    /// </summary>
    internal static readonly ushort[] RectifiedSonNeverSent =
        [0, 1, 2, 3, 4, 5, 6, 7, 98, 99, 100, 101, 102, 103, 104, 256, 257, 258, 264, 353, 354, 355, 356, 357, 358, 359, 360, 512, 513, 514, 515];

    private static Layout? _rectifiedSonLayout;

    /// <summary>Quest 7's layout (CAPF 174) with its event rules (<see cref="CityEvent.RectifiedSon"/>).</summary>
    internal static Layout RectifiedSonLayout => _rectifiedSonLayout ??= new(7, RectifiedSonPlayer, RectifiedSonOpening, RectifiedSonTroopsBases,
        RectifiedSonBases, RectifiedSonNeverSent) { Officers = RectifiedSonOfficers, Event = CityEvent.RectifiedSon };
}
