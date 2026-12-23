using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

/// <summary>The Musou a player gains from a hit it takes (<see cref="MusouTakenTestingRule"/>).</summary>
public sealed partial class ArenaMatch
{
    private static MusouTakenTestingRule _musouTakenRule = MusouTakenTestingRule.Share;

    /// <summary>The rule of every match started afterwards (set once at start).</summary>
    public static void UseMusouTakenRule(MusouTakenTestingRule rule) => _musouTakenRule = rule;

    public static MusouTakenTestingRule MusouTakenRule => _musouTakenRule;

    public const int TakenHitPower = 8;

    private int _takenTrace;
    private const int TakenTraceLines = 60;

    /// <summary>Event 38 to the struck player (role 0) after a hit it took and survived, by the rule in force.</summary>
    private void GainMusouTaken(int victim, int attacker, int lifeLost, ArenaBattleCodec.Events events)
    {
        if (WitherLocks(victim))
            return;
        if (_musouTakenRule == MusouTakenTestingRule.Share)
        {
            GainMusouFromDamage(victim, lifeLost, events);
            return;
        }
        // A vorpal hit takes Musou from the struck player instead (ArenaMatch.Vorpal.cs).
        if (_musouTakenRule == MusouTakenTestingRule.Off || _vorpal is { } vorpal && vorpal.Victim == victim ||
            _seats[victim] is not { Musou: { } gauge } || lifeLost <= 0)
            return;
        var reported = attacker >= 0 ? ReportedPower(attacker) : -1;
        var power = reported > 0 ? reported : TakenHitPower;
        var before = gauge.Value;
        if (!gauge.GainForHit(power, out var gain))
            return;
        NoteMusouTaken(victim, gain, gauge);
        ArenaBattleCodec.Musou(events, 0, gauge.Value);
        if (_takenTrace++ < TakenTraceLines)
            ConsoleLog.Info($"Arena match {Id}: p{victim} Musou for a hit taken from {(attacker >= 0 ? $"p{attacker} ({Move()} power " +
                $"{(reported > 0 ? reported.ToString() : $"unknown, {TakenHitPower}")})" : $"an NPC (power {TakenHitPower})")}, Life -{lifeLost}: " +
                $"+{gain}, {before} -> {gauge.Value}/{gauge.Maximum}.");
    }
}
