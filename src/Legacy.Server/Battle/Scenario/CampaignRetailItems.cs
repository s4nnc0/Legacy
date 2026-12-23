using System.Runtime.CompilerServices;

namespace Legacy.Server.Battle.Scenario;

internal static class CampaignRetailItems
{
    private sealed class State(ChestCarriers carriers)
    {
        public ChestCarriers Carriers { get; } = carriers;
        public bool[] Lasting { get; } = new bool[CampaignBattleRuntime.ItemSlots];
        public int Chests { get; set; }
        public int NoSlot { get; set; }
    }

    private static readonly ConditionalWeakTable<CampaignBattleRuntime, State> States = new();

    internal static bool LastingIn(CampaignBattleRuntime runtime, int slot) =>
        States.TryGetValue(runtime, out var state) && slot is >= 0 and < CampaignBattleRuntime.ItemSlots && state.Lasting[slot];

    /// <summary>The drop of a fallen leader: the kind of the one item and the meat buns.</summary>
    internal static (byte Kind, int Buns) Decide(CampaignBattleRuntime runtime, CampaignNpcSource source, Random random, (byte Kind, int Buns) today)
    {
        ArgumentNullException.ThrowIfNull(source);
        // The carriers are drawn at the battle's first drop, by the battle's own roll.
        var carriers = Of(runtime, random).Carriers;
        switch (source.Role)
        {
            case CampaignUnitRole.Soldier:
                return RetailItemDrops.IsSquadCaptain(true, RetailItemDrops.SquadPrototypeType, source.Base)
                    ? (RetailItemDrops.CaptainKind(random.Next(RetailItemDrops.CaptainRoll)), 0)
                    : ((byte)0, 0);
            case CampaignUnitRole.Field:
                var chest = source.Team <= 1 ? carriers.Fell(source.ObjectId) : (byte)0;
                return chest != 0 ? (chest, 0) : ((byte)0, RetailItemDrops.OfficerBuns);
            case CampaignUnitRole.SupplyOfficer:
                return today;
            default:
                return ((byte)0, 0);
        }
    }

    /// <summary>Whether a leader felled by another hand than the player's drops (a carrier still holding its chest).</summary>
    internal static bool CarrierFell(CampaignBattleRuntime runtime, CampaignNpcSource? source, Random random) =>
        source is { Role: CampaignUnitRole.Field, Team: <= 1 } && Of(runtime, random).Carriers.Carries(source.ObjectId);

    /// <summary>
    /// One item into the next free slot of the battle's (<paramref name="kinds"/> the slots' kinds): event 41 with the lasting flag for a
    /// chest; false (nothing sent) when no slot is free.
    /// </summary>
    internal static bool Spawn(CampaignBattleRuntime runtime, byte[] kinds, TimeSpan[] at, int[] xs, int[] zs, ref int next, byte kind, int x, int z,
        TimeSpan now, int sequence, List<byte[]> responses)
    {
        if (!RetailItemDrops.IsDropKind(kind))
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "A PvE fall drops only the kinds 1, 5, 18 and 20.");
        var state = Of(runtime, null);
        var slot = BattleItemField.FreeSlot(kinds, next);
        if (slot < 0)
        {
            state.NoSlot++;
            return false;
        }
        next = (slot + 1) % kinds.Length;
        var lasting = RetailItemDrops.IsChest(kind);
        kinds[slot] = kind;
        state.Lasting[slot] = lasting;
        at[slot] = now;
        xs[slot] = x;
        zs[slot] = z;
        responses.Add(CampaignBattleCodec.BuildItemSpawn(sequence, (byte)slot, kind, (ushort)Math.Clamp(x / 5, 0, 7999),
            (ushort)Math.Clamp(z / 5, 0, 7999), lasting));
        return true;
    }

    /// <summary>Frees every flask or meat bun older than <see cref="BattleItemField.ServerLifetime"/>; a chest stays.</summary>
    internal static void Expire(CampaignBattleRuntime runtime, byte[] kinds, TimeSpan[] at, TimeSpan now)
    {
        States.TryGetValue(runtime, out var state);
        for (var slot = 0; slot < kinds.Length; slot++)
            if (kinds[slot] != 0 && state?.Lasting[slot] != true && now - at[slot] > BattleItemField.ServerLifetime)
                kinds[slot] = 0;
    }

    /// <summary>
    /// A pickup the runtime took from <paramref name="slot"/> (its kind already cleared): a chest is counted and answered whatever its
    /// number (a Melee takes no cap).
    /// </summary>
    internal static bool Picked(CampaignBattleRuntime runtime, int slot, byte kind)
    {
        if (!States.TryGetValue(runtime, out var state))
            return !RetailItemDrops.IsChest(kind);
        state.Lasting[slot] = false;
        if (RetailItemDrops.IsChest(kind))
            state.Chests++;
        return true;
    }

    private static State Of(CampaignBattleRuntime runtime, Random? random)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        if (States.TryGetValue(runtime, out var state))
            return state;
        var officers = new List<(ushort Object, byte Team)>();
        foreach (var source in runtime.Plan.Sources)
            if (source.Role == CampaignUnitRole.Field && source.Team <= 1)
                officers.Add((source.ObjectId, source.Team));
        var roll = random ?? Random.Shared;
        state = new State(ChestCarriers.Choose(officers, roll.Next));
        States.AddOrUpdate(runtime, state);
        return state;
    }
}
