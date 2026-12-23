using System.Collections.Concurrent;
using Legacy.Server.Game.Scenario;

namespace Legacy.Server.Battle.Scenario;

/// <summary>
/// The draw k of a city quest battle with officers (<see cref="CityEvent"/>, quest 7): one a battle, made before its 02:06 (the world's
/// name pairs carry it) and handed to its runtime.
/// </summary>
internal static partial class QuestBattle
{
    private static readonly ConcurrentDictionary<int, int> CityDraws = new();

    /// <summary>
    /// The draw of <paramref name="battle"/> for this character: its set k once, else a random one of the rules' draws; 1 for any other
    /// battle.
    /// </summary>
    internal static int CityDrawFor(int characterId, QuestBattleTable.Row battle)
    {
        if (!Configuration.ProgressionRules.Retail || !CityQuestBattles.TryOf(battle, out _) || !CityQuestCapf.TryLayout(battle.Task, out var layout) ||
            layout.Event is not { } rules)
            return 1;
        if (CityDraws.TryRemove(characterId, out var set))
            return set;
        return rules.Draws[Random.Shared.Next(rules.Draws.Length)];
    }
}
