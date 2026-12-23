using Legacy.Server.Domain;

namespace Legacy.Server.Game.Scenario;

/// <summary>
/// The battles of the city quests the Clerk's Execute Quest runs (mode 9, the QUEST room 0x0003021A) under
/// <see cref="Configuration.ProgressionTestingRule.Retail"/>, one row a quest.
/// </summary>
public static class CityQuestBattles
{
    /// <summary>A city quest's battle and the rules of its end and hand-in.</summary>
    public sealed record Battle(QuestBattleTable.Row Row, ushort PlayerObject, IReadOnlyList<(ushort Knockouts, byte Grade)> Grades,
        IReadOnlyDictionary<byte, uint> Gold, IReadOnlyDictionary<byte, (byte Major, byte Minor)> Domestic, byte MajorSkill, byte MinorSkill)
    {
        /// <summary>The quest (the task of the battle).</summary>
        public ushort Quest => Row.Task;

        /// <summary>
        /// The grade of the end by the player's K.O.s: the first threshold reached (inclusive), 0 below the last (the quest failed).
        /// </summary>
        public byte GradeOf(int knockouts)
        {
            foreach (var (threshold, grade) in Grades)
                if (knockouts >= threshold)
                    return grade;
            return 0;
        }

        /// <summary>The lowest K.O.s of a success (the last threshold).</summary>
        public ushort SuccessKnockouts => Grades[^1].Knockouts;

        /// <summary>
        /// The grade by the whole seconds left on the clock when the event that ends the battle happens (quest 7: the fourth bandit chief),
        /// highest first, each threshold inclusive.
        /// </summary>
        public IReadOnlyList<(ushort SecondsLeft, byte Grade)>? TimeLeftGrades { get; init; }

        /// <summary>Whether the grade is by the time left (<see cref="TimeLeftGrades"/>): no K.O. goal and no K.O. texts.</summary>
        public bool ByTimeLeft => TimeLeftGrades is not null;

        /// <summary>The lowest K.O.s of a success, or null for a battle graded by the time left (it has no K.O. goal).</summary>
        public ushort? KnockoutGoal => ByTimeLeft || Grades.Count == 0 ? null : Grades[^1].Knockouts;

        /// <summary>
        /// The grade of <paramref name="secondsLeft"/> whole seconds left: the first threshold reached, 0 at none (or no such rule).
        /// </summary>
        public byte GradeOfTimeLeft(int secondsLeft)
        {
            foreach (var (threshold, grade) in TimeLeftGrades ?? [])
                if (secondsLeft >= threshold)
                    return grade;
            return 0;
        }

        /// <summary>The gold of the hand-in for <paramref name="grade"/> (2..7); 0 for any other.</summary>
        public uint GoldOf(byte grade) => Gold.TryGetValue(grade, out var gold) ? gold : 0;

        /// <summary>
        /// The five domestic gains (Commerce, Distribution, Military, Technology, Peace) of the hand-in for <paramref name="grade"/>.
        /// </summary>
        public byte[] DomesticOf(byte grade)
        {
            var gains = new byte[CharacterProgress.DomesticSkills];
            if (Domestic.TryGetValue(grade, out var pair))
            {
                gains[MajorSkill] = pair.Major;
                gains[MinorSkill] = pair.Minor;
            }
            return gains;
        }
    }

    public const ushort GatheringIronTexts = 35, GatheringIronTextCount = 9;

    /// <summary>
    /// The domestic skills of the header's command 28 (index → skill: 0 Commerce, 1 Distribution, 2 Military, 3 Technology, 4 Peace).
    /// </summary>
    public const byte Commerce = 0, Technology = 3;

    /// <summary>The domestic gains of a grade E quest by the grade reached, major / minor.</summary>
    public static IReadOnlyDictionary<byte, (byte Major, byte Minor)> GradeEDomestic { get; } = new Dictionary<byte, (byte, byte)>
    {
        [7] = (10, 5), [6] = (5, 2), [5] = (4, 1), [4] = (3, 1), [3] = (2, 1), [2] = (1, 1),
    };

    /// <summary>Quest 1, Gathering Iron.</summary>
    public static readonly Battle GatheringIron = new(
        // The world's Instructor pair is not this battle's (no Instructor): its pair 0 is written FFFF FFFF (QuestBattleCodec.City.cs).
        new QuestBattleTable.Row(1, 0, 600, GatheringIronTexts, GatheringIronTextCount, 0xFFFF, 0, 0, 0, ScenarioStage.Dojo, 1),
        PlayerObject: 2,
        Grades: [(Knockouts: 950, Grade: 7), (Knockouts: 600, Grade: 6), (Knockouts: 500, Grade: 5), (Knockouts: 400, Grade: 4),
            (Knockouts: 300, Grade: 3), (Knockouts: 200, Grade: 2)],
        Gold: new Dictionary<byte, uint> { [7] = 600, [6] = 300, [5] = 250, [4] = 200, [3] = 150, [2] = 100 },
        Domestic: GradeEDomestic,
        MajorSkill: Commerce,
        MinorSkill: Technology);

    public const ushort RectifiedSonTexts = 47, RectifiedSonTextCount = 23;

    /// <summary>The domestic skill of the header's command 28 second entry for quest 7 (index 1).</summary>
    public const byte Distribution = 1;

    /// <summary>Quest 7, Rectified Son (header 70199).</summary>
    public static readonly Battle RectifiedSon = new(
        new QuestBattleTable.Row(7, 0, 900, RectifiedSonTexts, RectifiedSonTextCount, 0xFFFF, 0, 0, 0, ScenarioStage.Dojo, 1),
        PlayerObject: 97,
        Grades: [],
        Gold: new Dictionary<byte, uint> { [7] = 600, [6] = 300, [5] = 250, [4] = 200, [3] = 150, [2] = 100 },
        Domestic: GradeEDomestic,
        MajorSkill: Commerce,
        MinorSkill: Distribution)
    {
        TimeLeftGrades = [(SecondsLeft: 675, Grade: 7), (SecondsLeft: 546, Grade: 6), (SecondsLeft: 445, Grade: 5), (SecondsLeft: 297, Grade: 4),
            (SecondsLeft: 148, Grade: 3), (SecondsLeft: 0, Grade: 2)],
    };

    /// <summary>The city quest battles, one a quest.</summary>
    public static IReadOnlyList<Battle> All { get; } = [GatheringIron, RectifiedSon];

    /// <summary>The battle of <paramref name="quest"/>.</summary>
    public static bool TryGet(int quest, out Battle battle)
    {
        battle = All.FirstOrDefault(item => item.Quest == quest)!;
        return battle is not null;
    }

    /// <summary>The city battle whose row is <paramref name="row"/> (the same instance).</summary>
    public static bool TryOf(QuestBattleTable.Row row, out Battle battle)
    {
        battle = All.FirstOrDefault(item => ReferenceEquals(item.Row, row))!;
        return battle is not null;
    }

    /// <summary>
    /// Results Honor (+55) of a city quest battle's success: the quest engine's one rule (<see cref="QuestResultsHonor"/>).
    /// </summary>
    public static uint ResultsHonor(int occupied, int upgrades, int knockouts) => QuestResultsHonor.Of(true, occupied, upgrades, knockouts);
}
