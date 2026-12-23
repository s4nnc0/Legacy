namespace Legacy.Server.Battle.Scenario;

/// <summary>The authored objects and bases of quest 1's battle ("Gathering Iron", mode 9, map 0, 10:00).</summary>
internal static partial class CityQuestCapf
{
    /// <summary>An authored object of a city quest: its id, prototype, place (CAPF units, 16 bits) and heading (0..7).</summary>
    internal readonly record struct Row(ushort Object, ushort Prototype, ushort X, ushort Z, byte Heading);

    /// <summary>The CAPF entry of quest 1.</summary>
    internal const int GatheringIronEntry = 1 + 0xA7;

    /// <summary>Quest 1's player: object 2, prototype 230, at (315, 265), heading 6 (participant 0 of team 0).</summary>
    internal static readonly Row GatheringIronPlayer = new(2, 230, 315, 265, 6);

    /// <summary>Quest 1's companion (object 3, prototype 256): never fielded.</summary>
    internal const ushort GatheringIronCompanion = 3;

    /// <summary>Quest 1's 22 enemy squads of byte 18 = 0, in the CAPF's order: on the field from the start.</summary>
    internal static readonly Row[] GatheringIronOpening =
    [
        new(258, 183, 295, 235, 4), new(260, 182, 235, 135, 4), new(263, 183, 175, 85, 4), new(276, 182, 285, 265, 2),
        new(277, 181, 195, 215, 2), new(284, 182, 215, 155, 3), new(285, 181, 175, 195, 3), new(291, 182, 165, 115, 4),
        new(293, 182, 325, 115, 4), new(295, 183, 175, 155, 3), new(296, 181, 225, 125, 3), new(321, 181, 195, 65, 4),
        new(322, 183, 205, 185, 3), new(350, 181, 175, 245, 4), new(352, 182, 305, 235, 4), new(356, 182, 325, 155, 4),
        new(357, 181, 225, 205, 4), new(358, 181, 135, 175, 4), new(372, 181, 195, 135, 4), new(377, 183, 265, 235, 4),
        new(378, 182, 285, 275, 2), new(380, 181, 155, 275, 4),
    ];

    /// <summary>
    /// The objects of quest 1 with byte 18 = 1 that are never sent (team 0's 0, 1, 34..40; team 1's 256, 257, 393..401; 512..515).
    /// </summary>
    internal static readonly ushort[] GatheringIronNeverSent =
        [0, 1, 34, 35, 36, 37, 38, 39, 40, 256, 257, 393, 394, 395, 396, 397, 398, 399, 400, 401, 512, 513, 514, 515];

    /// <summary>
    /// Quest 1's eleven bases in the 02:06 world, from LoadData/4002/0200.bin entry 168: owners without a hole on places 0..10, attribute 0
    /// for all.
    /// </summary>
    internal static readonly QuestBattleBases.Base[] GatheringIronBases =
    [
        new(2, 0, 5), new(2, 0, 2), new(3, 0, 0), new(2, 0, 2), new(1, 0, 2), new(1, 0, 5),
        new(2, 0, 2), new(2, 0, 2), new(1, 0, 2), new(3, 0, 0), new(3, 0, 0),
    ];

    /// <summary>The members of every group fielded here (prototypes 181, 182, 183); the leader is member 0.</summary>
    internal const int Members = 5;
}
