using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle.Scenario;

internal static class CampaignRetailEffects
{
    /// <summary>At most this many trace lines of the effects a battle.</summary>
    internal const int TraceLines = 20;

    private sealed class State(PveItemEffects effects, string tag)
    {
        public PveItemEffects Effects { get; } = effects;
        public string Tag { get; } = tag;
        public int Lines { get; set; }
    }

    private static readonly ConditionalWeakTable<CampaignBattleRuntime, State> States = new();

    /// <summary>The player's participant record in a Campaign 02:06 (after the 33-byte head and its u16 length).</summary>
    internal const int SpecialItemAt = QuestBattleCodec.ParticipantOffset + ArenaBattleCodec.RecordSpecialItemOffset;

    /// <summary>The battle's special item from its 02:06 (wire 20) and its configuration's Equipped Items (wire 36).</summary>
    internal static void Use(CampaignBattleRuntime runtime, ReadOnlySpan<byte> bootstrap, TimeProvider clock, long connectionId)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        var special = bootstrap.Length >= SpecialItemAt + 2 ? BinaryPrimitives.ReadUInt16BigEndian(bootstrap[SpecialItemAt..]) : (ushort)0;
        var wire36 = CampaignBattleCodec.ConfigurationOffset + RetailItemEffects.EquippedItemsWire;
        var on = bootstrap.Length > wire36 && RetailItemEffects.SpecialEffectsOn(bootstrap[wire36]);
        Use(runtime, special, on, clock, connectionId);
    }

    /// <summary>The battle's special item (0: none, nothing kept).</summary>
    internal static void Use(CampaignBattleRuntime runtime, ushort special, bool specialEffectsOn, TimeProvider clock, long connectionId)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        States.Remove(runtime);
        if (special == 0 || special > BattleItemElements.HighestItem)
            return;
        var state = new State(new PveItemEffects(special, specialEffectsOn, clock), $"Battle[{connectionId}]");
        States.AddOrUpdate(runtime, state);
        ConsoleLog.Info($"{state.Tag} Campaign {runtime.Plan.Campaign} special item (retail): {state.Effects.Describe()}.");
    }

    /// <summary>The battle's effects; null without a special item.</summary>
    internal static PveItemEffects? Of(CampaignBattleRuntime runtime) => States.TryGetValue(runtime, out var state) ? state.Effects : null;

    /// <summary>The population (event 32 of the player) went with 02:07's answer: the periods start.</summary>
    internal static void Bind(CampaignBattleRuntime runtime)
    {
        if (States.TryGetValue(runtime, out var state))
            state.Effects.Bind();
    }

    /// <summary>After a K.O. of the player.</summary>
    internal static void AfterKnockout(CampaignBattleRuntime runtime, CampaignNpcSource? source, bool leader, int sequence, List<byte[]> responses)
    {
        if (source is null || !States.TryGetValue(runtime, out var state) || state.Effects is not { Journal: true } effects || runtime.Outcome is not null)
            return;
        var type = RetailItemEffects.PrototypeType(source.Prototype);
        if (!RetailItemEffects.IsNamed(leader, type, source.Role == CampaignUnitRole.Juggernaut))
            return;
        var before = runtime.HealthOf(0);
        var amount = effects.JournalDue(((long)runtime.KnockoutCount << 16) | source.ObjectId);
        var after = runtime.AddPlayerLife(amount);
        if (after == before)
            return;
        responses.Add(CampaignBattleCodec.BuildHealth(sequence, 0, after));
        if (state.Lines++ < TraceLines)
            ConsoleLog.Info($"{state.Tag} Campaign Hua Tuo (item {effects.Special}): named enemy object {source.ObjectId} ({source.Role}, prototype " +
                $"{source.Prototype}, type {type}) fell, Life {before} → {after}.");
    }

    /// <summary>The world update's part: the end stops the effects; the Elixir's period; the Remedy's step and its event 38.</summary>
    internal static void Poll(CampaignBattleRuntime runtime, BattleMusouGauge? musou, int sequence, List<byte[]> responses)
    {
        if (!States.TryGetValue(runtime, out var state))
            return;
        var effects = state.Effects;
        if (runtime.Outcome is not null)
        {
            effects.End();
            return;
        }
        var before = runtime.HealthOf(0);
        var elixir = effects.ElixirDue(0);
        if (elixir > 0 && before > 0 && before < CampaignBattleRuntime.ParticipantHealth)
        {
            var after = runtime.AddPlayerLife(elixir);
            if (after != before)
            {
                responses.Add(CampaignBattleCodec.BuildHealth(sequence, 0, after));
                if (state.Lines++ < TraceLines)
                    ConsoleLog.Info($"{state.Tag} Campaign Elixir (item {effects.Special}): +{elixir} → Life {before} → {after}.");
            }
        }
        var remedy = effects.RemedyDue();
        if (remedy > 0 && musou is not null && musou.Regenerate(remedy))
        {
            responses.Add(BattleMusouGauge.BuildUpdate(sequence, 0, Math.Min(musou.Value, BattleMusouGauge.WireMaximum)));
            if (state.Lines++ < TraceLines)
                ConsoleLog.Info($"{state.Tag} Campaign Remedy (item {effects.Special}): +{remedy} Musou → {musou.Value}/{musou.Maximum}.");
        }
    }
}
