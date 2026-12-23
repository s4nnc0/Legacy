using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaNpcField
{
    private static TroopBaseReserveTestingRule _baseReserveRule = TroopBaseReserveTestingRule.Off;

    /// <summary>The rule of every field created afterwards (set once at start); a value outside the enum is refused.</summary>
    public static void UseBaseReserveRule(TroopBaseReserveTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new ArgumentOutOfRangeException(nameof(rule), rule, "testing.troopBaseReserve must be off or pool.");
        _baseReserveRule = rule;
    }

    public static TroopBaseReserveTestingRule BaseReserveRule => _baseReserveRule;

    /// <summary>A Troops base's reserve at its build and at every rebuild.</summary>
    public const int BaseReserveStart = ArenaBattleCodec.TroopBaseReserve;

    /// <summary>
    /// Under pool a squad of a Troops base comes back this long after its captain fell, the timer of the field's formations.
    /// </summary>
    public static readonly TimeSpan PoolTroopReturn = TimeSpan.FromSeconds(40);

    /// <summary>The <c>troop reserve:</c> lines of one field.</summary>
    public const int ReserveLineLimit = 150;

    private readonly TroopBaseReserveTestingRule _baseReserve = _baseReserveRule;
    private int[]? _baseReserves;
    private readonly int[] _reserveSent = new int[ObjectLimit];
    private readonly bool[] _reserveSentSet = new bool[ObjectLimit];
    private readonly int[] _reserveTake = new int[ObjectLimit];
    private int _baseReserveLines;

    /// <summary>Whether this field keeps the Troops bases' reserves (<see cref="TroopBaseReserveTestingRule.Pool"/>).</summary>
    public bool ReservePool => _baseReserve == TroopBaseReserveTestingRule.Pool;

    private int[] BaseReserves => _baseReserves ??= Enumerable.Repeat(BaseReserveStart, _bases.Length).ToArray();

    /// <summary>The start line of the rule.</summary>
    public static string BaseReserveStartLine(TroopBaseReserveTestingRule rule) =>
        $"Troop base reserve: {rule} (" + (rule == TroopBaseReserveTestingRule.Pool
            ? $"every troops base holds a reserve of {BaseReserveStart} soldiers, {BaseReserveStart} again at its capture; a squad whose time comes " +
              $"({PoolTroopReturn.TotalSeconds:0} s after its captain instead of {BaseTroopReturn.TotalSeconds:0} s, none while its captain stands, " +
              "no hold for a player's presence) returns with min(5, reserve) members " +
              "taken from it, its survivors that leave going back to it first, none while the reserve and its survivors are 0 until the base is captured; event 8 before its " +
              "event 15 carries the reserve before that return " +
              "and a seat that populates gets event 8 with every troops base's reserve; the base falls at " +
              $"{TroopQuota} K.O.s unchanged; a troop reserve: line per return, empty reserve and capture, at most {ReserveLineLimit} a match"
            : $"a troops base squad returns {BaseTroopReturn.TotalSeconds:0} s after its captain without end; event 8 = {BaseReserveStart} before " +
              "every event 15") + ").";

    /// <summary>The reserve of a Troops base now: under pool the server's (the value a seat that populates gets with event 8).</summary>
    public int TroopBaseReserveOf(int baseIndex) =>
        baseIndex < 0 || baseIndex >= _bases.Length || _bases[baseIndex].Definition.Type != 2 ? -1
            : ReservePool ? BaseReserves[baseIndex] : BaseReserveStart;

    /// <summary>
    /// The value of event 8 before the event 15 of a Troops base's squad: under pool the reserve before its last return, or its base's
    /// reserve now when it has not returned.
    /// </summary>
    public byte TroopReserveFor(ushort objectId)
    {
        if (!ReservePool)
            return BaseReserveStart;
        if (objectId < ObjectLimit && _reserveSentSet[objectId])
            return (byte)_reserveSent[objectId];
        return (byte)Math.Max(0, TroopBaseReserveOf(TroopsBaseOf(objectId)));
    }

    /// <summary>The Troops base whose reserve the group draws from: a soldier squad of a Troops base in its garrison, or −1.</summary>
    private int ReserveBaseIndex(Group group) =>
        group.Source.Base >= 0 && group.Source.Base < _bases.Length && _bases[group.Source.Base].Definition.Type == 2 &&
        _bases[group.Source.Base].Garrison.Contains(group) ? group.Source.Base : -1;

    /// <summary>
    /// Under pool, at a captain's fall: a squad of a Troops base in its garrison comes back <see cref="PoolTroopReturn"/> after it; any
    /// other group keeps its time.
    /// </summary>
    private DateTimeOffset BaseReserveReturnAt(Group group, DateTimeOffset now) =>
        ReserveBaseIndex(group) >= 0 ? now + PoolTroopReturn : group.ReturnAt;

    /// <summary>Under pool, in the step a squad's return is due (after the holds).</summary>
    private bool TakeBaseReserve(Group group, DateTimeOffset now)
    {
        var index = ReserveBaseIndex(group);
        if (index < 0)
            return true;
        var reserves = BaseReserves;
        var objectId = group.Source.ObjectId;
        // The survivors that leave with the return (event 33) were never K.O.'d: they go back to the reserve first, so 40 + 60 soldiers
        // still make the base's 100 K.O.s (TroopQuota).
        var survivors = group.Alive.Count(alive => alive);
        if (reserves[index] + survivors <= 0)
        {
            group.ReturnAt = DateTimeOffset.MaxValue;
            BaseReserveLine($"base {index} (owner {_bases[index].Owner}): object {objectId} does not return, the reserve is empty until the base is captured");
            return false;
        }
        var before = reserves[index] + survivors;
        var take = Math.Min(group.Source.GroupSize, before);
        reserves[index] = before - take;
        if (objectId < ObjectLimit)
        {
            _reserveSent[objectId] = before;
            _reserveSentSet[objectId] = true;
            _reserveTake[objectId] = take;
        }
        BaseReserveLine($"base {index} (owner {_bases[index].Owner}): object {objectId} returns with {take} of {group.Source.GroupSize} member(s), " +
            $"reserve {before} -> {before - take}, {survivors} survivor(s) back to it first, " +
            $"{(now - group.CaptainDownAt!.Value).TotalSeconds:0.0} s after its captain fell");
        return true;
    }

    /// <summary>Under pool, after a returning squad's members stood up: only the captain and the first k − 1 others stand.</summary>
    private void TrimToBaseReserve(Group group)
    {
        if (ReserveBaseIndex(group) < 0 || group.Source.ObjectId >= ObjectLimit)
            return;
        var take = _reserveTake[group.Source.ObjectId];
        for (var member = Math.Max(0, take - 1); member < group.Leader; member++)
            group.Alive[member] = false;
    }

    /// <summary>Under pool, at a capture of a Troops base: the new owner's garrison draws from a full reserve again.</summary>
    private void RefillBaseReserve(int index)
    {
        if (index < 0 || index >= _bases.Length || _bases[index].Definition.Type != 2)
            return;
        BaseReserves[index] = BaseReserveStart;
        BaseReserveLine($"base {index} captured (owner {_bases[index].Owner}): reserve {BaseReserveStart} again");
    }

    private void BaseReserveLine(string text)
    {
        if (_baseReserveLines >= ReserveLineLimit || Log is not { } log)
            return;
        _baseReserveLines++;
        log("troop reserve: " + text);
    }
}
