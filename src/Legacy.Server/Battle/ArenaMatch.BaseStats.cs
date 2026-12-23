using System.Numerics;
using Legacy.Server.Configuration;
using Legacy.Server.Game;

namespace Legacy.Server.Battle;

/// <summary>What a participant's own base gives it while at least one of its urns stands.</summary>
public sealed partial class ArenaMatch
{
    private static BaseStatsTestingRule _baseStatsRule = BaseStatsTestingRule.Off;

    /// <summary>The rule of every match started afterwards (set once at start).</summary>
    public static void UseBaseStatsRule(BaseStatsTestingRule rule) => _baseStatsRule = rule;

    public static BaseStatsTestingRule BaseStatsRule => _baseStatsRule;

    /// <summary>The 16 × 16 cells of the battle: the index of the first base in each, −1 for none; built once.</summary>
    private sbyte[]? _baseAtCell;

    private const int GridCells = 16;

    /// <summary>The base whose cell this is, or null (one array read, no search per hit or per NPC).</summary>
    private CampaignMeleeBase? BaseAtCell(int cellX, int cellZ)
    {
        if (_baseAtCell is null)
        {
            var cells = new sbyte[GridCells * GridCells];
            Array.Fill(cells, (sbyte)-1);
            for (var index = Math.Min(Rules.Bases.Count, CampaignMeleeLayouts.MaximumBases) - 1; index >= 0; index--)
                if (Rules.Bases[index] is { CellX: >= 0 and < GridCells, CellZ: >= 0 and < GridCells } item)
                    cells[item.CellZ * GridCells + item.CellX] = (sbyte)index;
            _baseAtCell = cells;
        }
        return cellX is >= 0 and < GridCells && cellZ is >= 0 and < GridCells && _baseAtCell[cellZ * GridCells + cellX] is >= 0 and var at
            ? Rules.Bases[at]
            : null;
    }

    /// <summary>The participant's own base while one of its urns stands, with the urns standing.</summary>
    private (CampaignMeleeBase Home, int Intact)? OwnBaseWithUrns(int participant)
    {
        if (Find(participant) is not { } player || HomeBaseOf(player) is not { } home)
            return null;
        var intact = UrnsPerBase - BitOperations.PopCount(_urnsBroken[home.Index]);
        return intact > 0 ? (home, intact) : null;
    }

    /// <summary>The element 1..5 the attacker's own base gives a hit without an orb, and the base (0, −1 for none).</summary>
    private (int Element, int Base) BaseHitElement(int participant) =>
        OwnBaseWithUrns(participant) is { } own && BaseElement(own.Home.Index) is >= 1 and <= 5 and var element
            ? (element, own.Home.Index)
            : (0, -1);

    /// <summary>The attacker's Attack and the target's Defense with their own bases; the note for the damage trace.</summary>
    private string WithBaseStats(int attacker, int target, ref int attack, ref int defense)
    {
        if (_baseStatsRule == BaseStatsTestingRule.Off)
            return "";
        var note = "";
        if (OwnBaseWithUrns(attacker) is { } mine)
        {
            var percent = BattleBaseElements.StatPercents(BaseElement(mine.Home.Index), mine.Home.IsSupply, Tier).Attack * mine.Intact / UrnsPerBase;
            attack += attack * percent / 100;
            if (percent > 0 && PlayerDamageTraced)
                note += $", Attack +{percent}% (base {mine.Home.Index}, {mine.Intact}/4 urns)";
        }
        if (OwnBaseWithUrns(target) is { } theirs)
        {
            var percent = BattleBaseElements.StatPercents(BaseElement(theirs.Home.Index), theirs.Home.IsSupply, Tier).Defense * theirs.Intact / UrnsPerBase;
            defense += defense * percent / 100;
            if (percent > 0 && PlayerDamageTraced)
                note += $", Defense +{percent}% (base {theirs.Home.Index}, {theirs.Intact}/4 urns)";
        }
        return note;
    }
}
