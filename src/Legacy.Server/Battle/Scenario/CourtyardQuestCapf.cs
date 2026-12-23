namespace Legacy.Server.Battle.Scenario;

internal static class CourtyardQuestCapf
{
    /// <summary>
    /// A group the server fields: its object, prototype, place (CAPF units), heading and its bodies (the prototype's group,
    /// LoadData/0002/00000004.bin +8).
    /// </summary>
    internal readonly record struct Unit(ushort Object, ushort Prototype, ushort X, ushort Z, byte Heading, byte Bodies);

    /// <summary>
    /// A target base: its place (event 6 / 17's index), type, centre (cell × 50 + 25) and the members of its garrison it fields.
    /// </summary>
    internal readonly record struct Target(byte Place, byte Type, ushort CentreX, ushort CentreZ, Unit[] Garrison)
    {
        public ushort[] Attribute { get; init; } = [];

        /// <summary>The base's walls: its cell of 50 CAPF units around the centre.</summary>
        public bool Inside(int x, int z) => Math.Abs(x - CentreX) <= 25 && Math.Abs(z - CentreZ) <= 25;
    }

    /// <summary>
    /// The lines of a TNG battle (local indices of its table): start, objective, hints, the first and the second target, the ends.
    /// </summary>
    internal sealed record Lines(ushort Start, ushort Objective, (ushort Text, double At)[] Hints, ushort[] FirstTaken, ushort[] SecondTaken,
        ushort? SecondObjective, ushort[] Success, ushort[] Failure)
    {
        public ushort[] StartMore { get; init; } = [];
        public ushort[] FirstEntry { get; init; } = [];
        public ushort[] SecondEntry { get; init; } = [];
        public ushort[] FirstKeyFall { get; init; } = [];
        public ushort? FirstObjective { get; init; }
        public bool SilentSecondEntry { get; init; }
    }

    /// <summary>One TNG battle.</summary>
    internal sealed record Battle(Game.Scenario.CourtyardQuests.Quest Quest, CityQuestCapf.Row Player, ushort Companion, QuestBattleBases.Base[] Bases,
        Unit[] Squads, Target[] Targets, (int Taken, byte Grade)[] Grades, ushort LeaderName, Lines Texts, ushort[] NeverSent)
    {
        /// <summary>The battle row (the task, the map, the time limit, the texts).</summary>
        public Game.Scenario.QuestBattleTable.Row Row => Quest.Row;

        /// <summary>The grade of the end by the targets taken: the first threshold reached, 0 (the quest failed) below the last.</summary>
        public byte GradeOf(int taken)
        {
            foreach (var (threshold, grade) in Grades)
                if (taken >= threshold)
                    return grade;
            return 0;
        }
    }

    /// <summary>The player within this many CAPF units of a target base's centre brings its garrison out.</summary>
    internal const int GarrisonNear = CityQuestCapf.GarrisonNear;

    /// <summary>A waiting group within this many CAPF units of the player may send a farther standing group off.</summary>
    internal const int KeepNear = CityQuestCapf.KeepNear;

    /// <summary>The bodies of every group fielded in 168 (prototypes 38, 172, 173, 181..185: a group of five).</summary>
    internal const byte Five = 5;

    internal static readonly Lines OfficerBasesLines = new(0, 1,
        [(Text: 5, At: 10), (Text: 6, At: 35), (Text: 7, At: 40), (Text: 8, At: 75)],
        [9, 10, 11], [12, 13], 2, [15], [16, 17, 18, 19]);

    /// <summary>168's forty squads (CAPF 335 team 1, objects 267..306, byte 18 = 1), in the CAPF's order.</summary>
    internal static readonly Unit[] OfficerBasesSquads =
    [
        new(267, 172, 105, 85, 4, Five), new(268, 173, 115, 95, 2, Five), new(269, 182, 115, 85, 2, Five), new(270, 173, 115, 105, 6, Five),
        new(271, 182, 105, 105, 2, Five), new(272, 182, 125, 105, 6, Five), new(273, 183, 115, 115, 6, Five), new(274, 182, 95, 115, 6, Five),
        new(275, 183, 85, 105, 4, Five), new(276, 182, 75, 105, 2, Five), new(277, 181, 105, 95, 2, Five), new(278, 183, 95, 105, 6, Five),
        new(279, 182, 55, 105, 4, Five), new(280, 181, 65, 105, 4, Five), new(281, 182, 65, 115, 4, Five), new(282, 181, 65, 125, 2, Five),
        new(283, 182, 75, 125, 6, Five), new(284, 181, 75, 115, 6, Five), new(285, 182, 85, 125, 6, Five), new(286, 172, 95, 125, 6, Five),
        new(287, 173, 105, 55, 4, Five), new(288, 182, 125, 75, 6, Five), new(289, 182, 105, 65, 2, Five), new(290, 182, 135, 75, 2, Five),
        new(291, 182, 125, 95, 6, Five), new(292, 183, 135, 105, 6, Five), new(293, 182, 115, 65, 4, Five), new(294, 183, 125, 115, 6, Five),
        new(295, 182, 125, 85, 6, Five), new(296, 181, 105, 75, 2, Five), new(297, 183, 125, 65, 6, Five), new(298, 182, 225, 115, 4, Five),
        new(299, 181, 235, 115, 4, Five), new(300, 182, 105, 115, 0, Five), new(301, 182, 215, 105, 2, Five), new(302, 182, 245, 115, 4, Five),
        new(303, 182, 245, 105, 2, Five), new(304, 182, 225, 105, 4, Five), new(305, 172, 235, 105, 6, Five), new(306, 173, 75, 135, 4, Five),
    ];

    /// <summary>168's two officer bases (places 0 and 1, type 4, owner 2) and the eight members of each garrison.</summary>
    internal static readonly Target[] OfficerBasesTargets =
    [
        new(0, 4, 75, 75,
        [
            new(510, 38, 65, 75, 4, Five), new(509, 184, 55, 55, 4, Five), new(508, 185, 95, 55, 4, Five), new(507, 172, 75, 65, 4, Five),
            new(506, 181, 85, 75, 4, Five), new(505, 173, 65, 85, 4, Five), new(504, 184, 55, 95, 4, Five), new(503, 185, 95, 95, 4, Five),
        ]),
        new(1, 4, 225, 75,
        [
            new(501, 38, 215, 75, 4, Five), new(500, 184, 205, 55, 4, Five), new(499, 185, 245, 55, 4, Five), new(498, 172, 225, 65, 4, Five),
            new(497, 181, 235, 75, 4, Five), new(496, 173, 215, 85, 4, Five), new(495, 184, 205, 95, 4, Five), new(494, 185, 245, 95, 4, Five),
        ]),
    ];

    /// <summary>168's nine bases in the 02:06 world (owner, attribute, type).</summary>
    internal static readonly QuestBattleBases.Base[] OfficerBasesBases =
    [
        new(2, 0, 4), new(2, 0, 4), new(3, 0, 0), new(3, 0, 0), new(3, 0, 0), new(3, 0, 0), new(3, 0, 0), new(2, 0, 5), new(1, 0, 5),
    ];

    /// <summary>The objects of CAPF 335 never sent (byte 18 = 1 outside the squads, the companion 7 and the player).</summary>
    internal static readonly ushort[] OfficerBasesNeverSent =
        [0, 1, 2, 4, 5, 6, 7, 8, 9, 10, 11, 12, 256, 257, 258, 259, 260, 261, 262, 263, 264, 265, 266, 512, 513, 514, 515, 516];

    /// <summary>168: the player object 3; the grade by the targets taken (S 2, C 1).</summary>
    internal static readonly Battle OfficerBases = new(Game.Scenario.CourtyardQuests.OfficerBases, new CityQuestCapf.Row(3, 230, 175, 75, 6), 7,
        OfficerBasesBases, OfficerBasesSquads, OfficerBasesTargets, [(Taken: 2, Grade: 7), (Taken: 1, Grade: 4)], 0, OfficerBasesLines,
        OfficerBasesNeverSent);

    /// <summary>The group of a Juggernaut (prototype 228: LoadData/0002/00000004.bin +8 = 1, a leader without members).</summary>
    internal const byte One = 1;

    /// <summary>The largest reserve of event 8.</summary>
    internal const int ReserveMaximum = 100;

    /// <summary>The grades of a TNG quest of two targets (2 → S, 1 → C) and of 172's one target (1 → S).</summary>
    private static readonly (int Taken, byte Grade)[] TwoTargets = [(Taken: 2, Grade: 7), (Taken: 1, Grade: 4)], OneTarget = [(Taken: 1, Grade: 7)];

    /// <summary>
    /// The player of CAPF 336 / 338 / 341 (object 3 at (145, 325), heading 6) and of 335 / 337 / 339 (object 3 at (175, 75)).
    /// </summary>
    private static readonly CityQuestCapf.Row WestStart = new(3, 230, 145, 325, 6), EastStart = new(3, 230, 175, 75, 6);

    /// <summary>The forty squads of CAPF 336 and 341 (team 1, objects 267..306, byte 18 = 1; 45 rows moved from 335's places).</summary>
    internal static readonly Unit[] WestSquads =
    [
        new(267, 172, 65, 305, 4, Five), new(268, 173, 75, 305, 2, Five), new(269, 182, 85, 305, 2, Five), new(270, 173, 95, 315, 6, Five),
        new(271, 182, 85, 315, 2, Five), new(272, 182, 75, 315, 6, Five), new(273, 183, 65, 315, 6, Five), new(274, 182, 65, 325, 6, Five),
        new(275, 183, 75, 325, 4, Five), new(276, 182, 85, 325, 2, Five), new(277, 181, 95, 325, 2, Five), new(278, 183, 65, 335, 6, Five),
        new(279, 182, 55, 325, 4, Five), new(280, 181, 55, 335, 4, Five), new(281, 182, 75, 335, 4, Five), new(282, 181, 65, 345, 2, Five),
        new(283, 182, 75, 345, 6, Five), new(284, 181, 85, 345, 6, Five), new(285, 182, 95, 345, 6, Five), new(286, 172, 95, 335, 6, Five),
        new(287, 173, 105, 335, 4, Five), new(288, 182, 105, 275, 6, Five), new(289, 182, 105, 265, 2, Five), new(290, 182, 115, 275, 2, Five),
        new(291, 182, 105, 285, 6, Five), new(292, 183, 115, 285, 6, Five), new(293, 182, 105, 295, 4, Five), new(294, 183, 115, 295, 6, Five),
        new(295, 182, 105, 305, 6, Five), new(296, 181, 115, 305, 2, Five), new(297, 183, 105, 315, 6, Five), new(298, 182, 115, 315, 4, Five),
        new(299, 181, 115, 335, 4, Five), new(300, 182, 105, 325, 0, Five),
    ];

    /// <summary>CAPF 336's last six squads (301..306).</summary>
    internal static readonly Unit[] CaptainBasesSquads =
    [
        .. WestSquads,
        new(301, 182, 185, 335, 2, Five), new(302, 182, 185, 315, 4, Five), new(303, 182, 195, 325, 2, Five), new(304, 182, 175, 315, 4, Five),
        new(305, 172, 115, 325, 6, Five), new(306, 173, 175, 335, 4, Five),
    ];

    /// <summary>CAPF 341's last six squads (301..306).</summary>
    internal static readonly Unit[] TankBasesSquads =
    [
        .. WestSquads,
        new(301, 182, 185, 315, 2, Five), new(302, 182, 115, 325, 4, Five), new(303, 182, 185, 335, 2, Five), new(304, 182, 175, 315, 4, Five),
        new(305, 172, 195, 325, 6, Five), new(306, 173, 175, 335, 4, Five),
    ];

    /// <summary>CAPF 337's squads: 335's but object 306 at (235, 125).</summary>
    internal static readonly Unit[] InfantryBasesSquads =
    [
        .. OfficerBasesSquads[..^1], new(306, 173, 235, 125, 4, Five),
    ];

    /// <summary>CAPF 339's squads: 335's but objects 298, 299, 302, 303 and 306 moved.</summary>
    internal static readonly Unit[] SupplyBaseSquads =
    [
        .. OfficerBasesSquads[..31],
        new(298, 182, 235, 115, 4, Five), new(299, 181, 245, 115, 4, Five), new(300, 182, 105, 115, 0, Five), new(301, 182, 215, 105, 2, Five),
        new(302, 182, 225, 115, 4, Five), new(303, 182, 155, 75, 2, Five), new(304, 182, 225, 105, 4, Five), new(305, 172, 235, 105, 6, Five),
        new(306, 173, 145, 75, 4, Five),
    ];

    /// <summary>169's two captain bases (owner 2), the client's garrisons after the enemy supply base of place 2 (511..505).</summary>
    internal static readonly Target[] CaptainBasesTargets =
    [
        new(7, 1, 75, 275,
        [
            new(503, 168, 55, 255, 4, Five), new(502, 168, 95, 255, 4, Five), new(501, 168, 55, 295, 4, Five), new(500, 168, 95, 295, 4, Five),
            new(499, 172, 75, 265, 4, Five), new(498, 181, 65, 275, 4, Five), new(497, 172, 85, 275, 4, Five), new(496, 181, 75, 285, 4, Five),
        ]) { Attribute = [20, 21, 22, 26] },
        new(8, 1, 75, 375,
        [
            new(494, 168, 55, 355, 4, Five), new(493, 168, 95, 355, 4, Five), new(492, 168, 55, 395, 4, Five), new(491, 168, 95, 395, 4, Five),
            new(490, 172, 75, 365, 4, Five), new(489, 181, 65, 375, 4, Five), new(488, 172, 85, 375, 4, Five), new(487, 181, 75, 385, 4, Five),
        ]) { Attribute = [23, 24, 25, 27] },
    ];

    /// <summary>170's two infantry bases (owner 2).</summary>
    internal static readonly Target[] InfantryBasesTargets =
    [
        new(0, 2, 75, 75,
        [
            new(510, 181, 55, 55, 4, Five), new(509, 182, 95, 55, 4, Five), new(508, 183, 65, 65, 4, Five), new(507, 181, 85, 65, 4, Five),
            new(506, 182, 65, 85, 4, Five), new(505, 183, 85, 85, 4, Five), new(504, 181, 55, 95, 4, Five), new(503, 182, 95, 95, 4, Five),
        ]) { Attribute = [20, 21, 22, 29] },
        new(1, 2, 225, 75,
        [
            new(501, 181, 205, 55, 4, Five), new(500, 182, 245, 55, 4, Five), new(499, 183, 215, 65, 4, Five), new(498, 181, 235, 65, 4, Five),
            new(497, 182, 215, 85, 4, Five), new(496, 183, 235, 85, 4, Five), new(495, 181, 205, 95, 4, Five), new(494, 182, 245, 95, 4, Five),
        ]) { Attribute = [23, 24, 30] },
    ];

    /// <summary>
    /// 172's enemy supply base, place 0 (1, 1), owner 2: the commander 511, the supply officers 510 (28 → 40) and 509, then four guards
    /// 508..505 of prototype 166.
    /// </summary>
    internal static readonly Target[] SupplyBaseTargets =
    [
        new(0, 5, 75, 75,
        [
            new(510, 40, 65, 75, 4, Five), new(509, 41, 85, 75, 4, Five), new(508, 166, 65, 65, 4, Five), new(507, 166, 85, 65, 4, Five),
            new(506, 166, 65, 85, 4, Five), new(505, 166, 85, 85, 4, Five),
        ]),
    ];

    /// <summary>174's two tank bases, after the enemy supply base of place 1 (511..505).</summary>
    internal static readonly Target[] TankBasesTargets =
    [
        new(7, 6, 75, 275, [new(503, 228, 65, 255, 4, One), new(502, 228, 95, 265, 4, One), new(501, 228, 55, 285, 4, One), new(500, 228, 85, 295, 4, One)])
        { Attribute = [20, 21, 22, 26] },
        new(8, 6, 75, 375, [new(498, 228, 65, 355, 4, One), new(497, 228, 95, 365, 4, One), new(496, 228, 55, 385, 4, One), new(495, 228, 85, 395, 4, One)])
        { Attribute = [23, 24, 27] },
    ];

    /// <summary>The nine bases of entries 336 / 337 / 339 / 341 in the 02:06 world (owner by side: 4 → 1; 5, 3 and 2 → 2; 0 → 3).</summary>
    internal static readonly QuestBattleBases.Base[] CaptainBasesBases =
        [new(3, 0, 0), new(3, 0, 0), new(2, 0, 5), new(3, 0, 0), new(1, 0, 5), new(3, 0, 0), new(3, 0, 0), new(2, 4, 1), new(2, 3, 1)];

    internal static readonly QuestBattleBases.Base[] InfantryBasesBases =
        [new(2, 1, 2), new(2, 0, 2), new(3, 0, 0), new(3, 0, 0), new(3, 0, 0), new(3, 0, 0), new(3, 0, 0), new(2, 0, 5), new(1, 0, 5)];

    internal static readonly QuestBattleBases.Base[] SupplyBaseBases =
        [new(2, 0, 5), new(2, 0, 2), new(1, 0, 5), new(3, 0, 0), new(3, 0, 0), new(3, 0, 0), new(3, 0, 0), new(3, 0, 0), new(3, 0, 0)];

    internal static readonly QuestBattleBases.Base[] TankBasesBases =
        [new(3, 0, 0), new(2, 0, 5), new(3, 0, 0), new(1, 0, 5), new(3, 0, 0), new(3, 0, 0), new(3, 0, 0), new(2, 5, 6), new(2, 2, 6)];

    /// <summary>
    /// 169's lines: #0, the objective #1, #5; inside the first target the way #6..#8, then its element (Wind #20..#22, #26; Vorpal
    /// #23..#25, #27); #9, #10, #11 after the first base.
    /// </summary>
    internal static readonly Lines CaptainBasesLines = new(0, 1, [], [9, 10, 11], [12, 13], 2, [15], [16, 17, 18, 19])
    {
        StartMore = [5], FirstEntry = [6, 7, 8],
    };

    /// <summary>170's lines: #0, the objective #1, #5 (t = 60 s).</summary>
    internal static readonly Lines InfantryBasesLines = new(0, 1, [], [10, 11], [12, 13], 2, [15], [16, 17, 18, 19])
    {
        StartMore = [5], FirstEntry = [6, 7, 8, 9, 25, 26, 27, 28], SilentSecondEntry = true,
    };

    /// <summary>
    /// 172's lines: #0, #5, the objective #1; inside the supply base #6, #7, #8, #12, #13, #14, #23, #28; #22 once at the fall of the first
    /// supply officer.
    /// </summary>
    internal static readonly Lines SupplyBaseLines = new(0, 1, [], [9, 11, 24, 25, 26, 27, 15], [], null, [17], [18, 19, 20, 21])
    {
        StartMore = [5], FirstEntry = [6, 7, 8, 12, 13, 14, 23, 28], FirstKeyFall = [22], FirstObjective = 2,
    };

    /// <summary>
    /// 174's lines: #0, the objective #1, #5, #25; inside the first target #6, #7, #8, #30, then its element (Lightning #20..#22, #26; Ice
    /// #23, #24, #27).
    /// </summary>
    internal static readonly Lines TankBasesLines = new(0, 1, [], [9, 10, 11], [12, 13], 2, [15], [16, 17, 18, 19])
    {
        StartMore = [5, 25], FirstEntry = [6, 7, 8, 30], SecondEntry = [28, 29],
    };

    /// <summary>169 TNG: Captain Bases, CAPF 336 (the player at (145, 325)).</summary>
    internal static readonly Battle CaptainBases = new(Game.Scenario.CourtyardQuests.CaptainBases, WestStart, 7, CaptainBasesBases,
        CaptainBasesSquads, CaptainBasesTargets, TwoTargets, 0, CaptainBasesLines, OfficerBasesNeverSent);

    /// <summary>170 TNG: Infantry Bases, CAPF 337 (the player at (175, 75)).</summary>
    internal static readonly Battle InfantryBases = new(Game.Scenario.CourtyardQuests.InfantryBases, EastStart, 7, InfantryBasesBases,
        InfantryBasesSquads, InfantryBasesTargets, TwoTargets, 0, InfantryBasesLines, OfficerBasesNeverSent);

    /// <summary>172 TNG: The Supply Base, CAPF 339 (the player at (175, 75)); one target, S with it.</summary>
    internal static readonly Battle SupplyBase = new(Game.Scenario.CourtyardQuests.SupplyBase, EastStart, 7, SupplyBaseBases,
        SupplyBaseSquads, SupplyBaseTargets, OneTarget, 0, SupplyBaseLines, OfficerBasesNeverSent);

    /// <summary>174 TNG: Tank Bases, CAPF 341 (the player at (145, 325)).</summary>
    internal static readonly Battle TankBases = new(Game.Scenario.CourtyardQuests.TankBases, WestStart, 7, TankBasesBases,
        TankBasesSquads, TankBasesTargets, TwoTargets, 0, TankBasesLines, OfficerBasesNeverSent);

    /// <summary>171's two tower bases (owner 2, type 3, the client's garrisons after the enemy supply base of place 2, 511..505).</summary>
    internal static readonly Target[] TowerBasesTargets =
    [
        new(7, 3, 75, 275,
        [
            new(503, 191, 55, 255, 4, Five), new(502, 191, 95, 255, 4, Five), new(501, 191, 55, 295, 4, Five), new(500, 191, 95, 295, 4, Five),
            new(499, 172, 65, 265, 4, Five), new(498, 173, 85, 265, 4, Five), new(497, 173, 65, 285, 4, Five), new(496, 172, 85, 285, 4, Five),
        ]) { Attribute = [20, 21, 22, 26] },
        new(8, 3, 75, 375,
        [
            new(494, 191, 55, 355, 4, Five), new(493, 191, 95, 355, 4, Five), new(492, 191, 55, 395, 4, Five), new(491, 191, 95, 395, 4, Five),
            new(490, 172, 65, 365, 4, Five), new(489, 173, 85, 365, 4, Five), new(488, 173, 65, 385, 4, Five), new(487, 172, 85, 385, 4, Five),
        ]) { Attribute = [23, 24, 27] },
    ];

    /// <summary>CAPF 338's nine bases in the 02:06 world: 341's but places 7 and 8 type 3 (0200.bin entry 338 kind 2 → type 3).</summary>
    internal static readonly QuestBattleBases.Base[] TowerBasesBases =
        [new(3, 0, 0), new(3, 0, 0), new(2, 0, 5), new(3, 0, 0), new(1, 0, 5), new(3, 0, 0), new(3, 0, 0), new(2, 5, 3), new(2, 2, 3)];

    /// <summary>
    /// 171's lines: #0, the objective #1, #5, #25; inside the first target #6, #7, #8, then its element (Lightning #20, #21, #22, #26; Ice
    /// #23, #24, #27).
    /// </summary>
    internal static readonly Lines TowerBasesLines = new(0, 1, [], [9, 10, 11], [12, 13], 2, [15], [16, 17, 18, 19])
    {
        StartMore = [5, 25], FirstEntry = [6, 7, 8],
    };

    /// <summary>171 TNG: Tower Bases, CAPF 338 (the player at (145, 325)): 341's squads, companion and objects never sent.</summary>
    internal static readonly Battle TowerBases = new(Game.Scenario.CourtyardQuests.TowerBases, WestStart, 7, TowerBasesBases,
        TankBasesSquads, TowerBasesTargets, TwoTargets, 0, TowerBasesLines, OfficerBasesNeverSent);

    /// <summary>The TNG battles, one a quest (168 the first row).</summary>
    internal static IReadOnlyList<Battle> All { get; } = [OfficerBases, CaptainBases, InfantryBases, SupplyBase, TankBases, TowerBases];

    /// <summary>The battle of the Courtyard quest <paramref name="task"/> under retail.</summary>
    internal static bool TryGet(int task, out Battle battle)
    {
        battle = Configuration.ProgressionRules.Retail ? All.FirstOrDefault(item => item.Row.Task == task)! : null!;
        return battle is not null;
    }

    /// <summary>The battle whose row is <paramref name="row"/> (the same instance) under retail.</summary>
    internal static bool TryOf(Game.Scenario.QuestBattleTable.Row row, out Battle battle)
    {
        battle = Configuration.ProgressionRules.Retail ? All.FirstOrDefault(item => ReferenceEquals(item.Row, row))! : null!;
        return battle is not null;
    }
}
