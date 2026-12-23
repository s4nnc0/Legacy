namespace Legacy.Server.Battle.Scenario;

/// <summary>The authored objects of quest 574's battle.</summary>
internal static class QuestBattleCapf
{
    /// <summary>An authored object: its id, prototype, place (CAPF units) and heading (0..7).</summary>
    internal readonly record struct Row(ushort Object, ushort Prototype, byte X, byte Z, byte Heading)
    {
        internal TutorialNpcSpawn Spawn => new(Object, Prototype, X, Z, Heading);
    }

    /// <summary>The CAPF entry of quest 574.</summary>
    internal const int Entry = 574 + 0xA7;

    /// <summary>The members of every group of these prototypes; the leader is member 0.</summary>
    internal const int Members = 5;

    /// <summary>The player: object 3, prototype 230, at (125, 95), heading 4 (participant 0 of team 0).</summary>
    internal static readonly Row Player = new(3, 230, 125, 95, 4);

    /// <summary>The commander "Liu Ren": object 259.</summary>
    internal static readonly Row Commander = new(259, 243, 145, 155, 0);

    /// <summary>
    /// The ruler: object 2, prototype 10, at (25, 5), heading 0, byte 18 = 1 (not on the field from the start; the lesson fields him to
    /// speak).
    /// </summary>
    internal static readonly Row Ruler = new(2, 10, 25, 5, 0);

    /// <summary>Phase 0, byte 18 = 0: the ten squads on the field from the start.</summary>
    internal static readonly Row[] Opening =
    [
        new(554, 181, 115, 95, 6), new(555, 183, 125, 105, 2), new(556, 181, 105, 95, 6), new(557, 183, 115, 115, 6),
        new(558, 181, 135, 115, 6), new(559, 183, 125, 115, 6), new(560, 181, 145, 95, 3), new(561, 183, 105, 95, 6),
        new(562, 181, 125, 125, 0), new(563, 183, 135, 125, 0),
    ];

    /// <summary>Phase 1, byte 18 = 1: the eight officers' formations (prototypes 42..49), fielded twice.</summary>
    internal static readonly Row[] Officers =
    [
        new(516, 42, 125, 105, 4), new(517, 43, 135, 115, 6), new(518, 44, 125, 115, 4), new(519, 45, 115, 115, 2),
        new(520, 46, 115, 125, 4), new(521, 47, 135, 125, 0), new(522, 48, 125, 125, 2), new(523, 49, 135, 95, 6),
    ];

    /// <summary>Phase 2, byte 18 = 1: the thirty squads (181 × 9, 183 × 9, 197 × 6, 198 × 6), in the CAPF's order.</summary>
    internal static readonly Row[] Troops =
    [
        new(524, 181, 125, 135, 5), new(525, 183, 115, 135, 2), new(526, 181, 135, 135, 5), new(527, 183, 145, 155, 0),
        new(528, 181, 115, 155, 4), new(529, 183, 155, 135, 6), new(530, 198, 155, 105, 5), new(531, 198, 155, 155, 7),
        new(532, 198, 95, 135, 3), new(533, 198, 95, 155, 1), new(534, 198, 95, 125, 6), new(535, 198, 155, 125, 4),
        new(536, 197, 155, 115, 4), new(537, 197, 105, 135, 4), new(538, 197, 145, 135, 2), new(539, 197, 95, 95, 2),
        new(540, 197, 95, 145, 4), new(541, 197, 135, 155, 6), new(542, 181, 105, 155, 0), new(543, 181, 95, 115, 2),
        new(544, 181, 125, 155, 0), new(545, 181, 155, 145, 5), new(546, 181, 145, 105, 0), new(547, 181, 105, 115, 0),
        new(548, 183, 145, 115, 4), new(549, 183, 95, 105, 2), new(550, 183, 125, 165, 4), new(551, 183, 155, 95, 6),
        new(552, 183, 105, 105, 6), new(553, 183, 105, 145, 6),
    ];

    /// <summary>The companions of team 0 (objects 7..10): never fielded here.</summary>
    internal static readonly ushort[] Companions = [7, 8, 9, 10];

    /// <summary>The neutrals at z 245 (objects 512..515): never fielded.</summary>
    internal static readonly ushort[] NeverFielded = [512, 513, 514, 515];

    /// <summary>Every body the battle can field: 50 + 40 + 40 + 150.</summary>
    internal static int Bodies => (Opening.Length + 2 * Officers.Length + Troops.Length) * Members;
}
