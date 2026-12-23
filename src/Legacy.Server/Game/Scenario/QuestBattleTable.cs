using Legacy.Server.Domain;

namespace Legacy.Server.Game.Scenario;

/// <summary>
/// The quest battles of the tutorial chain after the First Battle (mode 9, the QUEST room 0x0003021A), one row a task, under
/// <see cref="Configuration.ProgressionTestingRule.Retail"/>.
/// </summary>
public static class QuestBattleTable
{
    /// <summary>One quest battle.</summary>
    public sealed record Row(ushort Task, byte Map, int TimeLimitSeconds, ushort TextTable, ushort TextCount, ushort InstructorName,
        int EntryScript, int EntryValue, int FailScript, ScenarioStage Stage, uint Honor)
    {
        /// <summary>The CAPF entry of the task's authored objects.</summary>
        public int CapfEntry => Task + 0xA7;

        /// <summary>The world's +0: the time limit in ticks of 60 a second.</summary>
        public int TimeLimitTicks => checked(TimeLimitSeconds * 60);
    }

    /// <summary>Quest 574, "Upgrading with Flasks".</summary>
    public static readonly Row Flasks = new(574, 18, 13 * 60, 1181, 84, 55, 5740202, 1, 5740103, ScenarioStage.Flasks574, 1);

    /// <summary>Quest 545, "Base Fundamentals".</summary>
    public static readonly Row Bases = new(545, 17, 10 * 60, 1123, 39, 3, 5450202, 1, 5450103, ScenarioStage.Base545, 3);

    /// <summary>Quest 546, "Obtaining Items".</summary>
    public static readonly Row Items = new(546, 17, 15 * 60, 1125, 59, 48, 5460102, 1, 0, ScenarioStage.Items546, 1);

    /// <summary>The rows, by task.</summary>
    public static IReadOnlyList<Row> Rows { get; } = [Flasks, Bases, Items];

    public static bool TryGet(int task, out Row row)
    {
        row = Rows.FirstOrDefault(item => item.Task == task)!;
        return row is not null;
    }
}
