using Legacy.Server.Diagnostics;
using Legacy.Server.Game;

namespace Legacy.Server.Battle;

/// <summary>The server's copy of each base's element and of the urns a capture keeps broken.</summary>
public sealed partial class ArenaMatch
{
    private byte[]? _baseElement;

    /// <summary>Per wire owner (1 team 0, 2 team 1): the side's supply base fell.</summary>
    private readonly bool[] _supplyFallenOf = new bool[4];

    private byte[] BaseElements => _baseElement ??= Rules.Bases.Select(item => (byte)Math.Clamp(item.Affinity, 0, 6)).ToArray();

    private byte BaseElement(int baseIndex) =>
        baseIndex >= 0 && baseIndex < Rules.Bases.Count ? BaseElements[baseIndex] : BattleBaseElements.Unset;

    /// <summary>The element of a base as the clients hold it now.</summary>
    public byte ElementOfBase(int baseIndex) { lock (_gate) return BaseElement(baseIndex); }

    /// <summary>The recovery multiplier of a base of the player's or NPC's own side.</summary>
    private int RecoveryFactorOf(CampaignMeleeBase home) =>
        BattleBaseElements.RecoveryFactor(BaseElement(home.Index), home.IsSupply && !_npcs.HasFallen(home.Index), Tier);

    private byte KeptUrnsFor(byte owner) => owner is 1 or 2 && _supplyFallenOf[owner] ? SupplyFallUrns : (byte)0;

    /// <summary>Before event 6 of a base that changes hands: its element and the urns its new owner's side keeps broken.</summary>
    private void PrepareCapture(ArenaNpcField.BaseCapture capture, ushort capturer)
    {
        if (capture.Index >= Rules.Bases.Count || Rules.Bases[capture.Index].IsSupply)
            return;
        _urnsKept[capture.Index] = KeptUrnsFor(capture.Owner);
        var before = BaseElements[capture.Index];
        var player = Participants.FirstOrDefault(item => item.Spawn.ObjectId == capturer);
        var item = player?.Loadout?.SpecialItemId ?? 0;
        var (element, _) = BattleItemElements.Of(item);
        if (player is not null && element > 0)
            BaseElements[capture.Index] = (byte)element;
        ConsoleLog.Info($"Arena match {Id}: base {capture.Index} element {BaseElements[capture.Index]}" +
            (BaseElements[capture.Index] != before ? $" (was {before}) from p{player!.Index} item {item}" :
                player is null ? " kept (an NPC took it)" : $" kept (p{player.Index} item {item} has no orb)") +
            $"; urns kept broken 0x{_urnsKept[capture.Index]:X}.");
    }

    /// <summary>After the rebuild: the kept urns that stood before the capture break now (event 46 to every client).</summary>
    private void BreakKeptUrns(ArenaNpcField.BaseCapture capture, ushort capturer, Dictionary<long, List<byte[]>> outbound)
    {
        if (capture.Index >= Rules.Bases.Count || Rules.Bases[capture.Index].IsSupply || _urnsKept[capture.Index] == 0)
            return;
        foreach (var urn in _structures.Values.Where(item => item.Base == capture.Index && item.Urn >= 0 &&
                     (_urnsKept[capture.Index] & (1 << item.Urn)) != 0 && !_sceneBroken[item.Slot]))
            BreakUrn(urn, capturer, outbound);
    }
}
