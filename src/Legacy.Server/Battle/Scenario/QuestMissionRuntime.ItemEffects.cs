using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle.Scenario;

internal sealed partial class QuestMissionRuntime
{
    /// <summary>At most this many trace lines of the item effects a battle.</summary>
    internal const int RetailEffectLines = 20;

    private PveItemEffects? _effects;
    private QuestBattle.ItemPick _itemPick = QuestBattle.ItemPick.None;
    private string _itemsTag = "Battle";
    private int _effectLines;

    /// <summary>The room's items the battle carries.</summary>
    internal QuestBattle.ItemPick ItemPick => _itemPick;

    /// <summary>The special item's effects; null without a special item.</summary>
    internal PveItemEffects? RetailItems => _effects;

    /// <summary>Whether an enemy role is a member of its group (not its leader).</summary>
    internal bool IsMember(byte role) => role < _member.Length && _member[role];

    /// <summary>
    /// The Life upgrade level the Elixir counts by: the ring's Life level of the battle (QuestMissionRuntime.Flasks.cs, 0..5).
    /// </summary>
    internal int RetailItemsLifeLevel => StatLevelOf(TemperStat.Life);

    /// <summary>The room's items, at the bootstrap.</summary>
    internal void UseRetailItems(QuestBattle.ItemPick pick, bool specialEffectsOn, long connectionId)
    {
        _itemPick = pick;
        _itemsTag = $"Battle[{connectionId}]";
        _effects = pick.Special == 0 ? null : new PveItemEffects(pick.Special, specialEffectsOn, _clock);
        if (_effects is { } items)
            ConsoleLog.Info($"{_itemsTag} quest {_battle.Task} special item (retail): {items.Describe()}.");
    }

    /// <summary>Aged Wine in the record: the gauge starts full, as the client's does, with no event 38.</summary>
    internal void StartRetailItemsMusou()
    {
        if (_effects is { AgedWine: true } && _pveMusou is { } musou)
            musou.StartFull();
    }

    /// <summary>The player's event 32 went with 02:08's answer: the periods start.</summary>
    internal void BindRetailItems() => _effects?.Bind();

    private bool RetailItemsClosed => Ending != QuestEnding.None || Terminal;

    /// <summary>The player fell (its event 37 with 0): no period while down.</summary>
    private void RetailItemsDown() => _effects?.Down();

    /// <summary>The player came back (event 28): the periods again from now.</summary>
    private void RetailItemsUp() => _effects?.Up();

    /// <summary>
    /// After a K.O. of the player (<paramref name="target"/> fell to its hit): the Journal's Life when the body was a named enemy, event 37
    /// for role 0 in the same answer.
    /// </summary>
    private void RetailItemsAfterKnockout(byte target, int sequence, List<byte[]> packets)
    {
        if (_effects is not { Journal: true } items || RetailItemsClosed || _fellAt is not null)
            return;
        var prototype = _prototypeOf[target];
        var type = RetailItemEffects.PrototypeType(prototype);
        if (!RetailItemEffects.IsNamed(!_member[target], type, juggernaut: false))
            return;
        var amount = items.JournalDue(((long)_objectOf[target] << 8) | (byte)_phaseOf[target]);
        if (RetailItemsHeal(amount, sequence, packets, out var before) && _effectLines++ < RetailEffectLines)
            ConsoleLog.Info($"{_itemsTag} quest {_battle.Task} Hua Tuo (item {items.Special}): named enemy object {_objectOf[target]} " +
                $"(prototype {prototype}, type {type}) fell, Life {before} → {PlayerLife}/{TutorialStageCodec.InitialHealth}.");
    }

    /// <summary>The enemy NPC commander fell to a blow of <paramref name="attacker"/>.</summary>
    private void RetailItemsAfterCommanderFall(byte attacker, int sequence, List<byte[]> packets)
    {
        if (attacker != TutorialStageCodec.PlayerRole || _effects is not { Journal: true } items || RetailItemsClosed || _fellAt is not null)
            return;
        var amount = items.JournalDue(((long)QuestBattleCapf.Commander.Object << 8) | CommanderJournalKey);
        if (RetailItemsHeal(amount, sequence, packets, out var before) && _effectLines++ < RetailEffectLines)
            ConsoleLog.Info($"{_itemsTag} quest {_battle.Task} Hua Tuo (item {items.Special}): the enemy commander object " +
                $"{QuestBattleCapf.Commander.Object} (prototype {QuestBattleCapf.Commander.Prototype}) fell, Life {before} → {PlayerLife}/{TutorialStageCodec.InitialHealth}.");
    }

    /// <summary>The low byte of the commander's Journal key: no <see cref="QuestPhase"/> value, so no group's key meets it.</summary>
    private const byte CommanderJournalKey = 0xFF;

    /// <summary>The player's Life + <paramref name="clientAmount"/> of the client's units, event 37 for role 0 when it changed.</summary>
    private bool RetailItemsHeal(int clientAmount, int sequence, List<byte[]> packets, out ushort before)
    {
        before = _life[TutorialStageCodec.PlayerRole];
        if (clientAmount <= 0 || before == 0)
            return false;
        var after = PveItemEffects.Healed(before, clientAmount, TutorialStageCodec.InitialHealth, TutorialPlayerHealth.NativeMaximum);
        if (after == before)
            return false;
        _life[TutorialStageCodec.PlayerRole] = after;
        packets.Add(TutorialStageCodec.BuildHealth(sequence, TutorialStageCodec.PlayerRole,
            TutorialPlayerHealth.ToWire(TutorialStageCodec.PlayerRole, after), maximumRole: 127));
        return true;
    }

    /// <summary>The Remedy's step onto the gauge (no packet: the gauge's own flush sends it).</summary>
    private bool RetailItemsMusouStep()
    {
        if (_effects is not { Remedy: true } items || RetailItemsClosed || _fellAt is not null)
            return false;
        var amount = items.RemedyDue();
        if (amount <= 0 || _pveMusou is not { } musou || !musou.Regenerate(amount))
            return false;
        if (_effectLines++ < RetailEffectLines)
            ConsoleLog.Info($"{_itemsTag} quest {_battle.Task} Remedy (item {items.Special}): +{amount} Musou: {musou.Describe()}.");
        return true;
    }

    /// <summary>The poll's part: the end stops the effects; the Elixir's period; the Remedy's step and its event 38.</summary>
    private void RetailItemsPoll(int sequence, List<byte[]> packets)
    {
        if (_effects is not { } items)
            return;
        if (RetailItemsClosed)
        {
            items.End();
            return;
        }
        if (_fellAt is not null)
            return;
        var elixir = items.ElixirDue(RetailItemsLifeLevel);
        if (elixir > 0 && RetailItemsHeal(elixir, sequence, packets, out var before) && _effectLines++ < RetailEffectLines)
            ConsoleLog.Info($"{_itemsTag} quest {_battle.Task} Elixir (item {items.Special}, Life level {RetailItemsLifeLevel}): " +
                $"+{elixir} → Life {before} → {PlayerLife}/{TutorialStageCodec.InitialHealth}.");
        if (RetailItemsMusouStep() && _pveMusou is { } musou)
            musou.Flush(sequence, PveMusouClosed, _fellAt is not null, packets);
    }

    /// <summary>The next wake of the effects; null when none runs.</summary>
    private TimeSpan? RetailItemsNextDelay => RetailItemsClosed ? null : _effects?.NextDelay;
}
