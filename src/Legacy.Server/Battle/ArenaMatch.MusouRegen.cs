using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    private static MusouRegenTestingRule _musouRegenRule = MusouRegenTestingRule.Off;

    /// <summary>The rule of every match started afterwards (set once at start).</summary>
    public static void UseMusouRegenRule(MusouRegenTestingRule rule) => _musouRegenRule = rule;

    public static MusouRegenTestingRule MusouRegenRule => _musouRegenRule;

    private readonly MusouRegenTestingRule _musouRegen = _musouRegenRule;

    /// <summary>The Remedy: a special item that is item 48 or is made of it.</summary>
    public const ushort RemedyItem = 48;

    /// <summary>What the Remedy and red Life each refill a second away from the charge stance.</summary>
    public const int PassiveMusouPerSecond = 2;

    private DateTimeOffset _nextMusouRegen;

    /// <summary>The terms of the charge multiplier: 1 + upgrades + Remedy + red Life.</summary>
    public static int ChargeRate(int upgrades, bool remedy, bool redLife) =>
        BattleMusouGauge.ChargePerSecond * (1 + Math.Clamp(upgrades, 0, 5) + (remedy ? 1 : 0) + (redLife ? 1 : 0));

    private bool HasRemedy(int participant) =>
        Find(participant) is { } player && BattleItemElements.Has(SpecialItemOf(player), RemedyItem);

    private bool RedLife(int participant) =>
        _maximum[participant] > 0 && _health[participant] > 0 && _health[participant] * 4 < _maximum[participant];

    /// <summary>The charge stance's rate for this participant under this match's rule.</summary>
    private int ChargeRateOf(int participant, BattleMusouGauge gauge) =>
        _musouRegen == MusouRegenTestingRule.Table
            ? ChargeRate(gauge.MusouUpgrades, HasRemedy(participant), RedLife(participant))
            : BattleMusouGauge.ChargePerSecond;

    /// <summary>Once a second, away from the stance: the Remedy and red Life refill the gauge (event 38 to its owner).</summary>
    private void MusouRegenTick(DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        if (_musouRegen != MusouRegenTestingRule.Table || now < _nextMusouRegen)
            return;
        var seconds = _nextMusouRegen == default ? 1 : Math.Max(1, (int)((now - _nextMusouRegen).TotalSeconds) + 1);
        _nextMusouRegen = now + TimeSpan.FromSeconds(1);
        foreach (var participant in Participants)
        {
            var p = participant.Index;
            if (_down[p] || _seats[p]?.Musou is not { Charging: false } gauge || WitherLocks(p))
                continue;
            var sources = (HasRemedy(p) ? 1 : 0) + (RedLife(p) ? 1 : 0);
            if (sources > 0 && gauge.Regenerate(PassiveMusouPerSecond * sources * seconds))
                if (SpawnedRoleEvents) QueueGauge(outbound, p, p, gauge.Value); else
                Queue(outbound, p, ArenaBattleCodec.Musou(new ArenaBattleCodec.Events(), 0, gauge.Value));
        }
    }
}
