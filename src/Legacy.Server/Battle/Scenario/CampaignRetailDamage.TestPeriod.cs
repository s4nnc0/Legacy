using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;

namespace Legacy.Server.Battle.Scenario;

/// <summary>The same hits under testing.campaignDamage retail, without testing.progression (<see cref="CampaignDamage"/>).</summary>
internal static partial class CampaignRetailDamage
{
    /// <summary>
    /// The server's Life a hit between NPCs takes under testing.campaignDamage retail (<see cref="CampaignBattleRuntime.OfficerDamage"/>
    /// without it).
    /// </summary>
    internal const ushort BetweenNpcs = 60;

    /// <summary>The sides of the battle from the 02:06 the client gets.</summary>
    internal static void UseSides(CampaignBattleRuntime runtime, byte[] bootstrap, Character character, ushort weapon, long connectionId)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(bootstrap);
        ArgumentNullException.ThrowIfNull(character);
        if (!CampaignDamage.Ready)
            return;
        PveRetailSides? sides = null;
        try
        {
            sides = PveRetailSides.Of(bootstrap, character, 0, TutorialRetailDamage.LoadDataBaseOf);
        }
        catch (Exception exception) when (!Game.PeerCompanions.IsFatal(exception))
        {
            ConsoleLog.Warning($"Battle[{connectionId}] Campaign {runtime.Plan.Campaign} hits: the sides were not taken " +
                $"({exception.GetType().Name}: {exception.Message.Split('\n')[0].Trim()}).");
        }
        Use(runtime, sides, ArenaBattleProtocol.LifeOf(weapon), connectionId);
    }

    internal static ushort Shown(CampaignBattleRuntime runtime, CampaignNpcSource? source, int member, ushort remaining)
    {
        if (!States.TryGetValue(runtime, out var state))
            return remaining;
        if (source is null)
            return OfficerLifeBars.Shown(remaining, CampaignBattleRuntime.ParticipantHealth, state.PlayerMaximum);
        var leader = member == source.GroupSize - 1;
        var maximum = state.Sides.ClientMaximumOf(source.Prototype, leader);
        return maximum <= 1 ? remaining : OfficerLifeBars.Shown(remaining, leader ? source.LeaderHealth : source.SubordinateHealth, maximum);
    }

    /// <summary>
    /// The player's Life after an item of <paramref name="amount"/> on the client's scale: the highest one the client shows as its shown
    /// Life + the amount; false when the battle has no sides.
    /// </summary>
    internal static bool TryHeal(CampaignBattleRuntime runtime, ushort life, ushort amount, out ushort healed)
    {
        healed = life;
        const int Maximum = CampaignBattleRuntime.ParticipantHealth;
        if (!States.TryGetValue(runtime, out var state) || state.PlayerMaximum is 0 or >= Maximum)
            return false;
        var client = Math.Min(state.PlayerMaximum, OfficerLifeBars.Shown(life, Maximum, state.PlayerMaximum) + amount);
        healed = (ushort)(client * Maximum / state.PlayerMaximum);
        return true;
    }

    /// <summary>
    /// The Life of a member that takes the field: the leader's only for the leader itself; <paramref name="before"/> without the sides.
    /// </summary>
    internal static ushort FieldLife(CampaignBattleRuntime runtime, CampaignNpcSource source, int member, ushort before) =>
        !HasSides(runtime) ? before
        : member == source.GroupSize - 1 ? source.LeaderHealth : source.SubordinateHealth;
}
