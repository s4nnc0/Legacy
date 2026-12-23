using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

/// <summary>The seat's flask ring and upgrade levels at every bootstrap of it, as the client starts them.</summary>
public sealed partial class ArenaMatch
{
    public int ComboLevelOf(int participant) { lock (_gate) return _attackLevel[participant]; }

    public int MusouMaximumOf(int participant) { lock (_gate) return _seats[participant]?.Musou?.Maximum ?? 0; }

    internal void SeedStartItems(int participant)
    {
        lock (_gate)
        {
            var item = Find(participant)?.Loadout?.SpecialItemId ?? 0;
            var (flasks, comboOne, fullMusou) = BattleStartItems.Of(item);
            _flasks[participant] = flasks;
            _flaskColour[participant] = 0;
            SeedRingViews(participant);
            _upgradeLevelsSeeded[participant] = false;
            SeedUpgradeLevels(participant);
            if (comboOne)
                _attackLevel[participant] = Math.Max(_attackLevel[participant], 1);
            _lifeTwice[participant] = false;
            RestartTemperLevels(participant);
            if (fullMusou && _seats[participant] is { Musou: { } gauge })
                while (gauge.GainForAcceptedHit(0)) { }
            if (flasks > 0 || comboOne || fullMusou)
                ConsoleLog.Info($"Arena match {Id}: p{participant} special item {item} at the start: {flasks} flask(s) on the ring" +
                    $"{(comboOne ? ", Combo Upgrade level 1" : "")}{(fullMusou ? ", the Musou gauge full" : "")}.");
        }
    }
}
