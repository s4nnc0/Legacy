namespace Legacy.Server.Battle.Scenario;

/// <summary>The player's running flask upgrades under testing.campaignDamage retail (<see cref="CampaignDamage"/>).</summary>
internal static partial class CampaignRetailDamage
{
    /// <summary>One flask's 0x12C ticks, an advance's 0x708 and the cap 0xBB8 of every timer, at 60 ticks a second.</summary>
    internal static readonly TimeSpan FlaskTimer = TimeSpan.FromSeconds(5), AdvanceTimer = TimeSpan.FromSeconds(30), TimerCap = TimeSpan.FromSeconds(50);

    /// <summary>The least Life type 15 leaves.</summary>
    private const int LifeTwiceLeast = 100;

    private sealed partial class State
    {
        public TimeSpan AttackTwiceEnd, DefenseTwiceEnd, AdvanceEnd;

        /// <summary>The type of the last Advanced Upgrade.</summary>
        public byte Advance;

        public bool LifeTwice;
    }

    internal static void Upgraded(CampaignBattleRuntime runtime, byte type, int flasks)
    {
        if (!States.TryGetValue(runtime, out var state))
            return;
        var now = runtime.BattleTime;
        if (type == 2)
            state.AttackTwiceEnd = Extend(state.AttackTwiceEnd, now, FlaskTimer * flasks);
        else if (type == 3)
            state.DefenseTwiceEnd = Extend(state.DefenseTwiceEnd, now, FlaskTimer * flasks);
        else if (type is >= ArenaMatch.LifeTwiceAdvance and <= 62)
        {
            state.AdvanceEnd = Extend(state.AdvanceEnd, now, AdvanceTimer);
            state.Advance = type;
            if (type == ArenaMatch.LifeTwiceAdvance)
                DoubleLife(runtime, state);
        }
    }

    /// <summary>A timer of the client: added to what still runs, at most 0xBB8 ticks.</summary>
    private static TimeSpan Extend(TimeSpan end, TimeSpan now, TimeSpan add)
    {
        var extended = (end > now ? end : now) + add;
        return extended - now > TimerCap ? now + TimerCap : extended;
    }

    /// <summary>Type 15: the client's new Life and maximum, and the highest Life of the server that it shows so.</summary>
    private static void DoubleLife(CampaignBattleRuntime runtime, State state)
    {
        const int Maximum = CampaignBattleRuntime.ParticipantHealth;
        var life = runtime.HealthOf(0);
        var twice = Math.Max(LifeTwiceLeast, 2 * Shown(runtime, null, 0, life));
        if (!state.LifeTwice && state.PlayerMaximum is > 0 and <= Maximum / 2)
        {
            state.LifeTwice = true;
            state.PlayerMaximum *= 2;
        }
        if (state.LifeTwice)
            runtime.AddPlayerLife(Math.Min(state.PlayerMaximum, twice) * Maximum / state.PlayerMaximum - life);
    }

    /// <summary>The player's side of a hit now: the sides' own, with the upgrades that run.</summary>
    private static PveDamage.Fighter PlayerNow(CampaignBattleRuntime runtime, State state)
    {
        var (player, now) = (state.Sides.Player, runtime.BattleTime);
        var advance = BattleAdvanceStats.InForce(now < state.AdvanceEnd, state.Advance, specialItem: 0);
        var life = advance == 0 ? 0 : Shown(runtime, null, 0, runtime.HealthOf(0));
        var exempt = BattleAdvanceStats.SacrificeExempt(CampaignBattleCodec.CampaignMode, meleeType: 0, campaignType: 0);
        return player with
        {
            Attack = BattleAdvanceStats.Attack(now < state.AttackTwiceEnd ? player.Attack * 2 : player.Attack, advance, life, exempt),
            Defense = BattleAdvanceStats.Defense(now < state.DefenseTwiceEnd ? player.Defense * 2 : player.Defense, advance, life, exempt),
        };
    }
}
