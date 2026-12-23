using System.Buffers.Binary;

namespace Legacy.Server.Battle.Scenario;

/// <summary>The 02:06 world of a city quest with officers (<see cref="CityEvent"/>, quest 7).</summary>
internal static partial class QuestBattleCodec
{
    /// <summary>The world's offset of the three teams' names (+10 / +12 / +14).</summary>
    internal const int WorldTeamNamesOffset = 10;

    /// <summary>
    /// Writes the officers' bank, their name pairs for draw <paramref name="k"/> and the teams' names; the line for the log.
    /// </summary>
    internal static string WriteCityEvent(Span<byte> world, CityEvent rules, int k, Game.Scenario.QuestBattleTable.Row battle)
    {
        if (world.Length != TutorialBattleBootstrapCodec.WorldLength)
            throw new ArgumentException("The world is 0x571 bytes.", nameof(world));
        var names = rules.NamesOf(k);
        var pairs = new List<string>();
        for (var index = 0; index < rules.PlaceObjects.Length; index++)
        {
            var offset = rules.PlaceObjects.Order().ToList().IndexOf(rules.PlaceObjects[index]);
            var prototype = (ushort)(CityEvent.FirstPrototype + offset);
            var selector = (ushort)(CityEvent.FirstSelector + offset);
            BinaryPrimitives.WriteUInt16BigEndian(world[(TutorialBattleBootstrapCodec.WorldNpcOverridesOffset +
                (prototype - 2) * TutorialBattleBootstrapCodec.WorldNpcOverrideLength + 2)..], selector);
            WriteNamePair(world, CityEvent.FirstPair + offset, (ushort)(CityEvent.FirstModelRow + offset), names[index], battle.TextCount);
            pairs.Add($"{rules.PlaceObjects[index]}:p{prototype}/s{selector}/T{battle.TextTable}#{names[index]}");
        }
        WriteTeamNames(world, 0xFFFF, rules.TeamOneName, 0xFFFF, battle.TextCount);
        return $"Quest {battle.Task}: draw k = {k}; officers {string.Join(" ", pairs)}; teams FFFF {rules.TeamOneName:X4} FFFF (world +{WorldTeamNamesOffset}).";
    }

    internal static void WriteNamePair(Span<byte> world, int pair, ushort row, ushort name, int textCount)
    {
        if (pair is < 0 or >= 32 || row >= LeaderNamePair.RowCount || name >= textCount || name >= LeaderNamePair.TaskLocalLimit)
            throw new ArgumentOutOfRangeException(nameof(name), $"Pair {pair} ({row}, {name}): pair 0..31, the row below 0x94A, the name below the table's count.");
        var at = world.Slice(TutorialBattleBootstrapCodec.WorldModelNameOverridesOffset + pair * 4, 4);
        BinaryPrimitives.WriteUInt16BigEndian(at, row);
        BinaryPrimitives.WriteUInt16BigEndian(at[2..], name);
    }

    /// <summary>The teams' names at world +10 / +12 / +14: each 0xFFFF or a task-local text below <paramref name="textCount"/>.</summary>
    internal static void WriteTeamNames(Span<byte> world, ushort teamZero, ushort teamOne, ushort teamTwo, int textCount)
    {
        if (world.Length != TutorialBattleBootstrapCodec.WorldLength)
            throw new ArgumentException("The world is 0x571 bytes.", nameof(world));
        ushort[] names = [teamZero, teamOne, teamTwo];
        foreach (var name in names)
            if (name != 0xFFFF && (name >= textCount || name >= 0x8000))
                throw new ArgumentOutOfRangeException(nameof(teamOne), $"A team's name is 0xFFFF or a text below {textCount} ({name:X4}).");
        for (var team = 0; team < names.Length; team++)
            BinaryPrimitives.WriteUInt16BigEndian(world[(WorldTeamNamesOffset + team * 2)..], names[team]);
    }
}
