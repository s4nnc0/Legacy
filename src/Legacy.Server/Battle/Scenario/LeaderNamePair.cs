using System.Buffers.Binary;

namespace Legacy.Server.Battle.Scenario;

/// <summary>
/// The name of NPC row 0 in the 02:06 of the First Battle and of a quest battle under
/// <see cref="Configuration.ProgressionTestingRule.Retail"/>.
/// </summary>
internal static class LeaderNamePair
{
    /// <summary>Pair 1 in the world (pair 0 is the Instructor's).</summary>
    internal const int WorldPairOffset = TutorialBattleBootstrapCodec.WorldModelNameOverridesOffset + 4;

    internal const ushort Row = 0;

    internal const int RowCount = 0x94A;

    internal const int TaskLocalLimit = 1000;

    internal const ushort FirstBattleCaptain = 81;

    internal const ushort QuestOfficerLeaders = 0;

    internal const ushort BasesOfficerLeaders = 0;

    internal const ushort ItemsTrainingOfficers = 50;

    /// <summary>The name of row 0 for <paramref name="task"/> and the count of the task's table; false for a task without one.</summary>
    internal static bool TryName(ushort task, out ushort name, out int textCount)
    {
        // testing.progression retail: an Instructor's Courtyard quest's row 0 name of its own table (CourtyardQuestCapf.cs).
        if (Configuration.ProgressionRules.Retail && CourtyardQuestCapf.TryGet(task, out var courtyard))
        {
            name = courtyard.LeaderName;
            textCount = courtyard.Row.TextCount;
            return true;
        }
        switch (task)
        {
            case TutorialBattleBootstrapCodec.FirstBattleTaskId:
                name = FirstBattleCaptain;
                textCount = TutorialMissionPresentationCodec.LocalTextCount;
                return true;
            case 574:
                name = QuestOfficerLeaders;
                textCount = Game.Scenario.QuestBattleTable.Flasks.TextCount;
                return true;
            case 545:
                name = BasesOfficerLeaders;
                textCount = Game.Scenario.QuestBattleTable.Bases.TextCount;
                return true;
            case 546:
                name = ItemsTrainingOfficers;
                textCount = Game.Scenario.QuestBattleTable.Items.TextCount;
                return true;
            default:
                name = 0;
                textCount = 0;
                return false;
        }
    }

    /// <summary>Writes the pair for the task the 02:06 carries (configuration wire 24..25); the line for the log.</summary>
    internal static string Apply(byte[] packet, string where)
    {
        ArgumentNullException.ThrowIfNull(packet);
        if (packet.Length != TutorialBattleBootstrapCodec.PacketLength)
            throw new ArgumentException("The 02:06 is 1917 bytes.", nameof(packet));
        var task = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(CampaignBattleCodec.ConfigurationOffset + TutorialBattleBootstrapCodec.ConfigurationTaskIdOffset));
        if (!TryName(task, out var name, out var textCount))
            return $"{where} task {task}: no name pair for NPC row {Row}.";
        Write(packet.AsSpan(CampaignBattleCodec.WorldOffset, TutorialBattleBootstrapCodec.WorldLength), Row, name, textCount);
        return $"{where} task {task}: NPC row {Row} named by task-local text #{name} (world 0x{WorldPairOffset:X3}).";
    }

    internal static void Write(Span<byte> world, ushort row, ushort name, int textCount)
    {
        if (world.Length != TutorialBattleBootstrapCodec.WorldLength)
            throw new ArgumentException("The world is 0x571 bytes.", nameof(world));
        if (row >= RowCount || name >= textCount || name >= TaskLocalLimit)
            throw new ArgumentOutOfRangeException(nameof(name), $"Pair ({row}, {name}): the row below 0x94A, the name below {Math.Min(textCount, TaskLocalLimit)}.");
        var pair = world.Slice(WorldPairOffset, 4);
        BinaryPrimitives.WriteUInt16BigEndian(pair, row);
        BinaryPrimitives.WriteUInt16BigEndian(pair[2..], name);
    }
}
