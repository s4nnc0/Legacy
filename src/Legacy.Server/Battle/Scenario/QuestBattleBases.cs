namespace Legacy.Server.Battle.Scenario;

/// <summary>
/// The bases of a quest battle's 02:06 world, by task: world 0x155 + 4 × index for the 20 places: the owner, the attribute, the type and a
/// flag.
/// </summary>
internal static class QuestBattleBases
{
    /// <summary>World 0x155: four bytes a base place (the Campaign's world writes the same, CampaignBattleCodec.WriteBases).</summary>
    internal const int WorldOffset = 0x155;

    /// <summary>The places the client reads.</summary>
    internal const int Places = 20;

    /// <summary>One base of a task's world: its owner, attribute and type.</summary>
    internal readonly record struct Base(byte Owner, byte Element, byte Type);

    /// <summary>The bases of <paramref name="task"/>'s world in their order; empty for a task whose world keeps the zeros.</summary>
    internal static IReadOnlyList<Base> Of(ushort task) =>
        // testing.progression retail: an Instructor's Courtyard quest's bases of its CAPF entry (CourtyardQuestCapf.cs: 168's nine of entry
        // 335).
        Configuration.ProgressionRules.Retail && CourtyardQuestCapf.TryGet(task, out var courtyard) ? courtyard.Bases :
        // testing.progression retail: a city quest's eleven bases of its entry (CityQuestCapf.Layout.cs: quest 1's of entry 168).
        Configuration.ProgressionRules.Retail && CityQuestCapf.TryLayout(task, out var city) ? city.WorldBases :
        task switch
    {
        545 => [new(QuestBasesCapf.StartOwner, QuestBasesCapf.Element, QuestBasesCapf.Type)],
        // 546: the one base of entry 713 at cell (2, 2), side 2: owner 1, the attribute 6, type 1 (QuestItemsCapf.cs).
        546 => [new(QuestItemsCapf.StartOwner, QuestItemsCapf.Element, QuestItemsCapf.Type)],
        _ => [],
    };

    /// <summary>Writes the task's bases into the 02:06 world (0x571 bytes); nothing for a task without bases.</summary>
    internal static string? Write(Span<byte> world, ushort task)
    {
        if (world.Length != TutorialBattleBootstrapCodec.WorldLength)
            throw new ArgumentException("The world is 0x571 bytes.", nameof(world));
        var bases = Of(task);
        if (bases.Count == 0)
            return null;
        if (bases.Count > Places)
            throw new ArgumentOutOfRangeException(nameof(task), $"At most {Places} bases.");
        var section = world.Slice(WorldOffset, Places * 4);
        for (var index = 0; index < Places; index++)
        {
            var place = section.Slice(index * 4, 4);
            if (index < bases.Count)
            {
                var item = bases[index];
                if (item.Owner is 0 or > 3 || item.Element > 6 || item.Type > 6)
                    throw new ArgumentOutOfRangeException(nameof(task), "A base's owner 1..3, attribute 0..6, type 0..6.");
                place[0] = item.Owner;
                place[1] = QuestBaseCharm.ForClient(item.Element);
                place[2] = item.Type;
                place[3] = 0;
            }
            else
            {
                place[0] = 0xFF;
                place[1] = 6;
                place[2] = 0xFF;
                place[3] = 0;
            }
        }
        return $"task {task}: {bases.Count} base(s) in the world (0x{WorldOffset:X3}): " +
            string.Join(", ", bases.Select((item, index) => $"{index} owner {item.Owner}, attribute {QuestBaseCharm.ForClient(item.Element)}" +
                (QuestBaseCharm.ForClient(item.Element) != item.Element ? $" (authored {item.Element}, no charm)" : "") + $", type {item.Type}")) + ".";
    }
}
