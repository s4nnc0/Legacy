using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

internal sealed partial class TutorialMissionRuntime
{
    /// <summary>At most this many trace lines of the item effects an attempt.</summary>
    internal const int RetailEffectLines = 20;

    private PveItemEffects? _effects;
    private string _effectsTag = "Battle";
    private int _effectLines;
    private bool _effectHealPending;

    /// <summary>The special item's effects; null without a special item.</summary>
    internal PveItemEffects? RetailItems => _effects;

    /// <summary>Whether an enemy role of the retail waves is a member of its group (not its leader).</summary>
    internal bool IsRetailMember(byte role) => role < _retailMember.Length && _retailMember[role];

    /// <summary>The Life upgrade level the Elixir counts by: the First Battle holds no Flask ring of the upgrades, so 0.</summary>
    internal int RetailItemsLifeLevel => 0;

    /// <summary>The special item of the bootstrap's player record (wire 20) and its configuration's Equipped Items (wire 36).</summary>
    internal void UseRetailItems(ReadOnlySpan<byte> bootstrap, long connectionId)
    {
        _effectsTag = $"Battle[{connectionId}]";
        var special = Scenario.QuestBattleCodec.SpecialItemOf(bootstrap);
        _effects = special == 0 ? null : new PveItemEffects(special, Scenario.QuestBattleCodec.SpecialEffectsOn(bootstrap), _clock);
        if (_effects is { } effects)
            ConsoleLog.Info($"{_effectsTag} First Battle special item (retail): {effects.Describe()}.");
    }

    /// <summary>Aged Wine in the record: the gauge starts full, as the client's does, with no event 38.</summary>
    internal void StartRetailItemsMusou()
    {
        if (_effects is { AgedWine: true } && _pveMusou is { } musou)
            musou.StartFull();
    }

    /// <summary>The player's event 32 went with 02:08's answer: the periods start.</summary>
    internal void BindRetailItems() => _effects?.Bind();

    private bool RetailItemsClosed => _retailEnding is not null || _progress.IsTerminal;

    /// <summary>The player fell: no period while down.</summary>
    private void RetailItemsDown() => _effects?.Down();

    /// <summary>The player came back (event 28): the periods again from now.</summary>
    private void RetailItemsUp() => _effects?.Up();

    /// <summary>
    /// An enemy fell to a hit of <paramref name="attacker"/>: the Journal's Life when the player felled a named enemy (event 37 in this
    /// answer's poll, after the enemy's event 4 and the K.O. count).
    /// </summary>
    private void RetailItemsAfterDefeat(byte attacker, byte target, TutorialEnemyIdentity enemy)
    {
        if (_effects is not { Journal: true } effects || attacker != TutorialStageCodec.PlayerRole || RetailItemsClosed || _retailFellAt is not null ||
            _health[TutorialStageCodec.PlayerRole] == 0)
            return;
        var leader = _retailWaves ? !_retailMember[target] : enemy.Member == 0;
        var prototype = PrototypeOf(enemy);
        var type = RetailItemEffects.PrototypeType(prototype);
        if (!RetailItemEffects.IsNamed(leader, type, juggernaut: false))
            return;
        var before = _health[TutorialStageCodec.PlayerRole];
        var after = PveItemEffects.Healed(before, effects.JournalDue(target), TutorialStageCodec.InitialHealth, TutorialPlayerHealth.NativeMaximum);
        if (after == before)
            return;
        _health[TutorialStageCodec.PlayerRole] = after;
        _effectHealPending = true;
        if (_effectLines++ < RetailEffectLines)
            ConsoleLog.Info($"{_effectsTag} First Battle Hua Tuo (item {effects.Special}): named enemy object {enemy.AuthoredObject} (prototype {prototype}, " +
                $"type {type}) fell, Life {before} → {after}/{TutorialStageCodec.InitialHealth}.");
    }

    /// <summary>The Remedy's step onto the gauge (no packet: the gauge's own flush sends it).</summary>
    private bool RetailItemsMusouStep()
    {
        if (_effects is not { Remedy: true } effects || RetailItemsClosed || _retailFellAt is not null)
            return false;
        var amount = effects.RemedyDue();
        if (amount <= 0 || _pveMusou is not { } musou || !musou.Regenerate(amount))
            return false;
        if (_effectLines++ < RetailEffectLines)
            ConsoleLog.Info($"{_effectsTag} First Battle Remedy (item {effects.Special}): +{amount} Musou: {musou.Describe()}.");
        return true;
    }

    /// <summary>The poll's part: the end stops the effects; the Journal's event 37, the Elixir's period, the Remedy's step.</summary>
    private void RetailItemsPoll(int sequence, List<byte[]> packets)
    {
        if (_effects is not { } effects)
            return;
        if (_retailFellAt is not null || _health[TutorialStageCodec.PlayerRole] == 0)
            _effectHealPending = false;
        // A Journal's Life of this answer's fall goes with it, also when that fall began the end.
        if (_effectHealPending)
        {
            packets.Add(TutorialStageCodec.BuildHealth(sequence, TutorialStageCodec.PlayerRole,
                RetailHealthWire(TutorialStageCodec.PlayerRole, _health[TutorialStageCodec.PlayerRole]), maximumRole: 127));
            _effectHealPending = false;
        }
        if (RetailItemsClosed)
        {
            effects.End();
            return;
        }
        if (_retailFellAt is not null)
            return;
        var before = _health[TutorialStageCodec.PlayerRole];
        var elixir = effects.ElixirDue(RetailItemsLifeLevel);
        var after = PveItemEffects.Healed(before, elixir, TutorialStageCodec.InitialHealth, TutorialPlayerHealth.NativeMaximum);
        if (after != before)
        {
            _health[TutorialStageCodec.PlayerRole] = after;
            packets.Add(TutorialStageCodec.BuildHealth(sequence, TutorialStageCodec.PlayerRole,
                RetailHealthWire(TutorialStageCodec.PlayerRole, after), maximumRole: 127));
            if (_effectLines++ < RetailEffectLines)
                ConsoleLog.Info($"{_effectsTag} First Battle Elixir (item {effects.Special}, Life level {RetailItemsLifeLevel}): +{elixir} → Life {before} → " +
                    $"{after}/{TutorialStageCodec.InitialHealth}.");
        }
        if (RetailItemsMusouStep() && _pveMusou is { } musou)
            musou.Flush(sequence, PveMusouClosed, RetailPlayerDown, packets);
    }

    /// <summary>The sooner of <paramref name="cue"/> and the effects' next period; the cue alone without effects.</summary>
    private TimeSpan? RetailItemsSooner(TimeSpan? cue)
    {
        if (_effects is not { } effects || RetailItemsClosed || effects.NextDelay is not { } next)
            return cue;
        return cue is null || next < cue ? next : cue;
    }
}
