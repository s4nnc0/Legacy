namespace Legacy.Server.Battle.Scenario;

/// <summary>The morale of quest 574's enemies on the client.</summary>
internal sealed partial class QuestMissionRuntime
{
    /// <summary>The team of the enemies' authored objects 516..563.</summary>
    internal const byte EnemyTeam = 2;

    /// <summary>The enemies' morale the client holds now: its team reset's until the first command 89.</summary>
    private byte _enemyMorale = TutorialRetailWaves.ResetMorale;

    /// <summary>The enemies' morale the client holds now (<see cref="TutorialRetailWaves.MaximumAt"/>).</summary>
    internal byte EnemyMorale => _enemyMorale;

    /// <summary>The enemies' morale of a phase: 2 while the officers' formations (base 1) stand, 0 otherwise.</summary>
    internal static byte MoraleOf(QuestPhase phase) =>
        phase is QuestPhase.Officers or QuestPhase.OfficersAgain ? TutorialRetailWaves.CaptainMorale : TutorialRetailWaves.OpeningMorale;

    /// <summary>Command 89 for team 2 when the morale of <paramref name="phase"/> differs from the client's.</summary>
    private bool SetEnemyMorale(int sequence, List<byte[]> packets, QuestPhase phase)
    {
        var morale = MoraleOf(phase);
        if (morale == _enemyMorale)
            return true;
        if (morale < _enemyMorale)
            for (var role = FirstEnemyRole; role <= LastEnemyRole; role++)
                if (_roleState[role] != RoleFree)
                    return false;
        packets.Add(TutorialRetailWaves.BuildMorale(sequence, EnemyTeam, morale));
        _enemyMorale = morale;
        return true;
    }

    /// <summary>A body's maximum on the client at the enemies' morale, from its own one (<paramref name="maximum"/>, morale 2).</summary>
    private ushort AtEnemyMorale(ushort maximum) => checked((ushort)TutorialRetailWaves.MaximumAt(_enemyMorale, maximum));
}
