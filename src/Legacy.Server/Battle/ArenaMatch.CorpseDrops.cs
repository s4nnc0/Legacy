using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

/// <summary>An NPC's drop appears where and when its body disappears.</summary>
public sealed partial class ArenaMatch
{
    private static DropTimingTestingRule _dropTimingRule = DropTimingTestingRule.Immediate;

    /// <summary>The rule of every match started afterwards (set once at start).</summary>
    public static void UseDropTimingRule(DropTimingTestingRule rule) => _dropTimingRule = rule;

    public static DropTimingTestingRule DropTimingRule => _dropTimingRule;

    /// <summary>The longest a drop waits for its corpse: above an airborne death's ≈2.1 s.</summary>
    public static readonly TimeSpan DropHoldLimit = TimeSpan.FromSeconds(3.5);

    private static readonly string LimitReason = $"the {DropHoldLimit.TotalSeconds:0.#} s limit";

    private const int DropTraceLinesPerMinute = 30;

    private readonly DropTimingTestingRule _dropTiming = _dropTimingRule;
    private readonly byte[] _heldKind = new byte[NpcIds.Capacity];
    private readonly byte[] _heldBuns = new byte[NpcIds.Capacity];
    private readonly bool[] _heldLasting = new bool[NpcIds.Capacity];
    private readonly DateTimeOffset[] _heldAt = new DateTimeOffset[NpcIds.Capacity];
    private readonly (int X, int Z)[] _heldPlace = new (int X, int Z)[NpcIds.Capacity];
    private readonly sbyte[] _heldOwner = new sbyte[NpcIds.Capacity];
    private readonly bool[] _corpseGone = new bool[NpcIds.Capacity];
    private int _heldCount;
    private int _dropTrace;
    private DateTimeOffset _dropTraceWindow = DateTimeOffset.MinValue;

    /// <summary>At the fall: the drop waits for the corpse; false when it goes at once (rule off, nothing to drop).</summary>
    private bool HoldDrop(ushort role, byte kind, int buns, bool lasting, (int X, int Z) place, DateTimeOffset now)
    {
        if (_dropTiming != DropTimingTestingRule.Corpse || role >= _heldAt.Length || kind == 0 && buns == 0)
            return false;
        if (_heldAt[role] == default)
            _heldCount++;
        _heldKind[role] = kind;
        _heldBuns[role] = (byte)buns;
        _heldLasting[role] = lasting;
        _heldAt[role] = now;
        _heldPlace[role] = place;
        _heldOwner[role] = (sbyte)_npcOwner[role];
        _corpseGone[role] = false;
        return true;
    }

    /// <summary>C2S 17 of a role: the reporting client removed its corpse (only the owner at the fall is believed).</summary>
    private void NoteCorpseGone(int participant, ushort role)
    {
        if (role < _heldAt.Length && _heldAt[role] != default && (_heldOwner[role] == participant || _npcOwner[role] == participant))
            _corpseGone[role] = true;
    }

    /// <summary>After a report: the drops whose corpse its client removed.</summary>
    private void ReleaseGoneCorpses(DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        if (_heldCount == 0)
            return;
        for (var role = 0; role < _heldAt.Length; role++)
            if (_corpseGone[role] && _heldAt[role] != default)
                ReleaseDrop((ushort)role, now, "the owner's C2S 17", outbound);
    }

    /// <summary>Every tick before the NPCs stream: the drops that waited <see cref="DropHoldLimit"/>; none after the end.</summary>
    private void ReleaseHeldDrops(DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        if (_heldCount == 0)
            return;
        for (var role = 0; role < _heldAt.Length; role++)
        {
            if (_heldAt[role] == default)
                continue;
            if (Outcome is not null)
                ForgetDrop((ushort)role);
            else if (now - _heldAt[role] >= DropHoldLimit)
                ReleaseDrop((ushort)role, now, LimitReason, outbound);
        }
    }

    /// <summary>Before event 29 of new groups: a role that still holds a drop lets it go first.</summary>
    private void ReleaseReusedRoles(IReadOnlyList<ArenaNpcGroup> spawned, DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        if (_heldCount == 0)
            return;
        foreach (var group in spawned)
            foreach (var role in RolesOf(group))
                if (role < _heldAt.Length && _heldAt[role] != default)
                    ReleaseDrop(role, now, "the role's reuse", outbound);
    }

    private void ReleaseDrop(ushort role, DateTimeOffset now, string reason, Dictionary<long, List<byte[]>> outbound)
    {
        var (x, z) = _npcPlaced[role] ? _npcPlaces[role] : _heldPlace[role];
        _npcPlaced[role] = false;
        var (kind, buns, lasting, heldFor) = (_heldKind[role], _heldBuns[role], _heldLasting[role], now - _heldAt[role]);
        ForgetDrop(role);
        if (kind != 0)
            SpawnItem(kind, x, z, now, outbound, lasting);
        for (var bun = 0; bun < buns; bun++)
            SpawnItem(CampaignBattleRuntime.BunKind, x + (bun == 0 ? -40 : 40), z, now, outbound);
        if (DropTraceAllowed(now))
            AuthorityLine($"drop of role {role} (kind {kind}{(buns > 0 ? $", {buns} bun(s)" : "")}) released by " +
                $"{reason} after {heldFor.TotalMilliseconds:0} ms at {x}/{z}.");
    }

    private bool DropTraceAllowed(DateTimeOffset now)
    {
        if (now - _dropTraceWindow >= TimeSpan.FromMinutes(1))
        {
            _dropTraceWindow = now;
            _dropTrace = 0;
        }
        return _dropTrace++ < DropTraceLinesPerMinute;
    }

    private void ForgetDrop(ushort role)
    {
        if (_heldAt[role] == default)
            return;
        _heldAt[role] = default;
        _heldKind[role] = 0;
        _heldBuns[role] = 0;
        _corpseGone[role] = false;
        _heldCount--;
    }

    public bool HoldsDropOf(ushort role) { lock (_gate) return role < _heldAt.Length && _heldAt[role] != default; }
}
