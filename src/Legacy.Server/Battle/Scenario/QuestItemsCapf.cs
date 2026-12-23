namespace Legacy.Server.Battle.Scenario;

/// <summary>The authored objects, the base and the crates of quest 546's battle ("Obtaining Items", mode 9, map 17, 15:00).</summary>
internal static class QuestItemsCapf
{
    /// <summary>The CAPF entry of quest 546.</summary>
    internal const int Entry = 546 + 0xA7;

    /// <summary>The player: object 3, prototype 230, at (165, 75), heading 0 (participant 0 of team 0).</summary>
    internal static readonly QuestBattleCapf.Row Player = new(3, 230, 165, 75, 0);

    internal static readonly QuestBattleCapf.Row Instructor = new(2, 2, 225, 5, 2);

    /// <summary>
    /// The prototype of <see cref="Instructor"/>: the bank's row (prototype − 2) the 02:06 of 546 gives the Instructor's selector.
    /// </summary>
    internal const ushort InstructorPrototype = 2;

    /// <summary>The four training officers of team 1 (objects 267..270, prototypes 30..33), byte 18 = 1, in the CAPF's order.</summary>
    internal static readonly QuestBattleCapf.Row[] TrainingOfficers =
    [
        new(267, 30, 75, 165, 1), new(268, 31, 75, 95, 2), new(269, 32, 165, 165, 0), new(270, 33, 165, 95, 0),
    ];

    /// <summary>The 87 squads of the neutrals (objects 523..609), byte 18 = 0, in the CAPF's order.</summary>
    internal static readonly QuestBattleCapf.Row[] Squads =
    [
        new(523, 196, 95, 85, 5), new(524, 196, 135, 95, 6), new(525, 196, 175, 115, 2), new(526, 196, 155, 165, 0),
        new(527, 196, 135, 165, 4), new(528, 196, 75, 115, 6), new(529, 196, 115, 95, 2), new(530, 196, 95, 155, 2),
        new(531, 196, 155, 95, 6), new(532, 196, 65, 125, 5), new(533, 196, 155, 175, 6), new(534, 196, 115, 155, 2),
        new(535, 196, 105, 75, 0), new(536, 196, 155, 115, 4), new(537, 196, 95, 135, 6), new(538, 198, 135, 85, 0),
        new(539, 198, 85, 85, 6), new(540, 198, 75, 125, 4), new(541, 198, 115, 165, 6), new(542, 198, 175, 165, 6),
        new(543, 198, 185, 125, 4), new(544, 198, 135, 75, 0), new(545, 198, 95, 95, 2), new(546, 198, 175, 155, 4),
        new(547, 198, 165, 105, 6), new(548, 198, 85, 135, 6), new(549, 198, 125, 175, 4), new(550, 198, 175, 175, 0),
        new(551, 198, 75, 155, 2), new(552, 198, 155, 135, 4), new(553, 197, 85, 95, 4), new(554, 197, 125, 95, 4),
        new(555, 197, 145, 95, 2), new(556, 197, 165, 115, 2), new(557, 197, 165, 155, 4), new(558, 197, 145, 155, 6),
        new(559, 197, 95, 165, 0), new(560, 197, 95, 105, 4), new(561, 197, 75, 85, 0), new(562, 197, 115, 85, 2),
        new(563, 197, 175, 95, 4), new(564, 197, 155, 125, 6), new(565, 197, 155, 155, 0), new(566, 197, 145, 175, 4),
        new(567, 197, 95, 145, 0), new(568, 181, 95, 115, 0), new(569, 181, 65, 145, 2), new(570, 181, 105, 95, 0),
        new(571, 181, 125, 85, 5), new(572, 181, 155, 105, 0), new(573, 181, 165, 135, 4), new(574, 181, 165, 175, 3),
        new(575, 181, 135, 155, 6), new(576, 181, 85, 155, 0), new(577, 181, 85, 145, 5), new(578, 181, 75, 105, 0),
        new(579, 181, 105, 85, 4), new(580, 181, 175, 125, 3), new(581, 181, 175, 145, 6), new(582, 183, 105, 155, 4),
        new(583, 183, 125, 155, 6), new(584, 183, 85, 115, 4), new(585, 183, 75, 145, 6), new(586, 183, 175, 135, 4),
        new(587, 183, 145, 165, 6), new(588, 183, 125, 75, 4), new(589, 183, 155, 145, 6), new(590, 183, 105, 165, 4),
        new(591, 183, 95, 125, 6), new(592, 183, 85, 105, 4), new(593, 183, 135, 175, 6), new(594, 183, 115, 175, 4),
        new(595, 183, 165, 125, 6), new(596, 182, 115, 75, 0), new(597, 182, 95, 75, 6), new(598, 182, 65, 115, 6),
        new(599, 182, 75, 135, 0), new(600, 182, 105, 175, 0), new(601, 182, 185, 135, 6), new(602, 182, 185, 145, 0),
        new(603, 182, 175, 105, 0), new(604, 182, 85, 75, 6), new(605, 182, 185, 115, 0), new(606, 182, 125, 165, 0),
        new(607, 182, 185, 155, 6), new(608, 182, 165, 145, 0), new(609, 182, 185, 165, 0),
    ];

    /// <summary>The base's index in the battle.</summary>
    internal const byte BaseIndex = 0;

    /// <summary>The base's cell (LoadData/4002/0200.bin entry 713: CellX 2, CellZ 2).</summary>
    internal const int BaseCellX = 2, BaseCellZ = 2;

    /// <summary>The base's centre in CAPF units: (125, 125).</summary>
    internal const int BaseCentreX = BaseCellX * 50 + 25, BaseCentreZ = BaseCellZ * 50 + 25;

    /// <summary>
    /// The base in the bootstrap's world: owner 1 (side 2, team 0's), the attribute 6, type 1 (kind 0 + 1, a captain base, as 545's).
    /// </summary>
    internal const byte StartOwner = 1, Element = 6, Type = 1;

    /// <summary>A crate of the scene (LoadData/0002/0300.bin entry 713, kind 9): its scene index and its place in action units.</summary>
    internal readonly record struct Crate(byte SceneObject, int X, int Z);

    /// <summary>The three crates (kind 9) at their scene places (the world's / 2: (8556, 3261), (8173, 3269), (7746, 3274)).</summary>
    internal static readonly Crate[] Crates = [new(0, 8556, 3261), new(1, 8173, 3269), new(2, 7746, 3274)];

    /// <summary>A pot of the scene (kind 10, objects 16..23) at its place in action units.</summary>
    internal static readonly Crate[] Pots =
    [
        new(16, 6060, 3047), new(17, 9392, 5967), new(18, 7984, 9407), new(19, 6504, 8913), new(20, 3122, 8507), new(21, 2599, 5996),
        new(22, 3601, 4007), new(23, 6146, 3052),
    ];

    /// <summary>The CAPF row of a fielded object of 546 (the squads, the training officers); false for another.</summary>
    internal static bool TryRow(ushort authoredObject, out QuestBattleCapf.Row row)
    {
        foreach (var item in Squads.Concat(TrainingOfficers))
            if (item.Object == authoredObject)
            {
                row = item;
                return true;
            }
        row = Player;
        return false;
    }

    /// <summary>Whether <paramref name="authoredObject"/> is one of the four training officers (team 1).</summary>
    internal static bool IsTrainingOfficer(ushort authoredObject) => authoredObject is >= 267 and <= 270;
}
