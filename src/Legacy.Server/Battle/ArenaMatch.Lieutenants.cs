using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Game;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    private static LieutenantTestingRule _lieutenantRule = LieutenantTestingRule.Off;

    /// <summary>The rule of every match created afterwards (set once at start).</summary>
    public static void UseLieutenantRule(LieutenantTestingRule rule) => _lieutenantRule = rule;

    public static LieutenantTestingRule LieutenantRule => _lieutenantRule;

    public const byte FirstLieutenantRole = 120;
    public const ushort LieutenantLife = 140;
    public const ushort FirstTeamCompanion = 256, SecondTeamCompanion = 269;

    /// <summary>The client clamps event 29's x / 10 and z / 10 at 0x4F.</summary>
    private const int LieutenantPlaceLimit = 790;

    private readonly LieutenantTestingRule _lieutenants = _lieutenantRule;
    private readonly CampaignMeleeObject?[] _ltRow = new CampaignMeleeObject?[ArenaBattleCodec.RoleCount];
    private readonly bool[] _ltPresent = new bool[ArenaBattleCodec.RoleCount];
    private readonly bool[] _ltRetired = new bool[ArenaBattleCodec.RoleCount];
    private readonly bool[] _ltSeen = new bool[ArenaBattleCodec.RoleCount * ArenaBattleCodec.RoleCount];

    public static byte LieutenantRoleOf(int participant) => (byte)(FirstLieutenantRole + participant);

    /// <summary>The world id of a master's lieutenant.</summary>
    public static ushort LieutenantIdOf(int participant) => NpcIds.World(FirstLieutenantRole + participant);

    /// <summary>The master a world id names as a lieutenant (120 + master in the shared numbering), or a value outside 0..7.</summary>
    private static int MasterOfId(int id) => id is >= 0 and <= ushort.MaxValue ? NpcIds.SharedOf((ushort)id) - FirstLieutenantRole : -1;

    public static ushort CompanionPrototypeOf(int participant) =>
        (ushort)(participant % 2 == 0 ? FirstTeamCompanion + participant / 2 : SecondTeamCompanion + participant / 2);

    private bool SeenBy(int viewer, int master) => _ltSeen[viewer * ArenaBattleCodec.RoleCount + master];

    private void Seen(int viewer, int master, bool value) => _ltSeen[viewer * ArenaBattleCodec.RoleCount + master] = value;

    /// <summary>At the creation: the companion row and the reserved role of every participant, when the battle allows one.</summary>
    private void PlanLieutenants()
    {
        if (_lieutenants == LieutenantTestingRule.Off)
            return;
        IReadOnlyList<CampaignMeleeObject> authored = [];
        var reason = Rules.Mode != PvpKind.Melee.BattleMode ? $"battle mode {Rules.Mode} is not the Melee Confront"
            : !ArenaBattleCodec.HasOfficerLife(Rules) ? $"variant {Rules.Variant} is not the Confront"
            : Rules.Map == 20 ? "map 20 makes the melee type 9, which has no lieutenant"
            : Rules.Layouts is not { } layouts || !layouts.TryGetObjects(Rules.Map, Rules.Variant, out authored) ? "no layout"
            : "";
        if (reason.Length > 0)
        {
            ConsoleLog.Info($"Arena match {Id}: lieutenants: none ({reason}).");
            return;
        }
        var notes = new List<string>();
        foreach (var participant in Participants)
        {
            var p = participant.Index;
            var prototype = CompanionPrototypeOf(p);
            var rows = authored.Where(row => row.Prototype == prototype).ToList();
            var role = LieutenantRoleOf(p);
            if (rows.Count != 1 || rows[0] is not { ObjectId: <= 0x2FF, Heading: <= 7, X: <= LieutenantPlaceLimit, Z: <= LieutenantPlaceLimit } row)
            {
                notes.Add($"p{p} none ({rows.Count} row(s) of prototype {prototype})");
                continue;
            }
            if (!_npcs.Reserve(LieutenantIdOf(p)))
            {
                notes.Add($"p{p} none (role {role} is taken)");
                continue;
            }
            _ltRow[p] = row;
            notes.Add($"p{p} object {row.ObjectId} (prototype {prototype}) at {row.X}/{row.Z} role {role}");
        }
        ConsoleLog.Info($"Arena match {Id}: lieutenants ({_lieutenants}): {string.Join("; ", notes)}.");
    }

    private CampaignNpcGroup LieutenantGroup(int master) =>
        new(LieutenantPlace(master), LieutenantRoleOf(master), [], LieutenantMaximum(master), 0);

    /// <summary>
    /// A seat's population (before its event 43): the lieutenants already on the field (event 29, then event 30 with the master), then its
    /// own: event 29 in its reply (it owns it).
    /// </summary>
    private List<byte[]> LateLieutenants(int viewer, int sequence, Dictionary<long, List<byte[]>> outbound)
    {
        var packets = new List<byte[]>();
        if (_lieutenants == LieutenantTestingRule.Off)
            return packets;
        for (var master = 0; master < ArenaBattleCodec.RoleCount; master++)
        {
            if (master == viewer || !_ltPresent[master] || _ltRow[master] is null || !LieutenantShownTo(master))
                continue;
            packets.Add(CampaignBattleCodec.BuildNpcGroup(sequence, LieutenantGroup(master)));
            packets.Add(ArenaBattleCodec.Handover(new ArenaBattleCodec.Events(), (byte)master, LieutenantRoleOf(master)).Build(sequence));
            if (LateLieutenantLife(master, sequence) is { } life)
                packets.Add(life);
            Seen(viewer, master, true);
        }
        if (_ltRow[viewer] is null || _ltPresent[viewer] || _ltRetired[viewer])
            return packets;
        var role = LieutenantRoleOf(viewer);
        var id = LieutenantIdOf(viewer);
        _ltPresent[viewer] = true;
        _npcOwner[id] = viewer;
        _ownerSince[id] = _clock();
        _npcPlaced[id] = false;
        if (PlayerMapShared) NoteMapLieutenant(viewer, LieutenantPlace(viewer));
        packets.Add(CampaignBattleCodec.BuildNpcGroup(sequence, LieutenantGroup(viewer)));
        Seen(viewer, viewer, true);
        foreach (var other in PopulatedSeats(viewer))
        {
            Queue(outbound, other.Participant,
            [
                CampaignBattleCodec.BuildNpcGroup(other.Sequence, LieutenantGroup(viewer)),
                ArenaBattleCodec.Handover(new ArenaBattleCodec.Events(), (byte)viewer, role).Build(other.Sequence),
                ArenaBattleCodec.Activate(new ArenaBattleCodec.Events()).Build(other.Sequence),
            ]);
            Seen(other.Participant, viewer, true);
        }
        LieutenantLog($"Arena match {Id}: p{viewer} lieutenant appears: object {_ltRow[viewer]!.ObjectId} role {role} at " +
            $"{LieutenantPlace(viewer).X}/{LieutenantPlace(viewer).Z}, Life {LieutenantMaximum(viewer)} " +
            $"({Find(viewer)?.Loadout?.Lieutenant?.Name ?? "the client's generic lieutenant"}).");
        return packets;
    }

    /// <summary>Its master left the battle: event 33 to the seats that have it, no owner, no retries; it does not return.</summary>
    private void RetireLieutenantOf(int master, Dictionary<long, List<byte[]>> outbound)
    {
        if (!_ltPresent[master])
            return;
        var role = LieutenantRoleOf(master);
        var id = LieutenantIdOf(master);
        foreach (var seat in PopulatedSeats(-1))
            if (SeenBy(seat.Participant, master))
            {
                Queue(outbound, seat.Participant, [CampaignBattleCodec.BuildRetire(seat.Sequence, role)]);
                Seen(seat.Participant, master, false);
            }
        for (var viewer = 0; viewer < ArenaBattleCodec.RoleCount; viewer++)
        {
            Seen(viewer, master, false);
            _handoverRetries.Remove((viewer, id));
        }
        _npcOwner[id] = NoOwner;
        _transferTo[id] = NoOwner;
        _ltPresent[master] = false;
        _ltRetired[master] = true;
        if (_ltFlasks is not null) ForgetLieutenantFlasks(master);
        LieutenantLog($"Arena match {Id}: p{master} left; its lieutenant (role {role}) leaves with it.");
    }

    /// <summary>A seat bound again: its client knows no lieutenant until its population.</summary>
    private void ForgetLieutenantSeat(int viewer)
    {
        if (_lieutenants == LieutenantTestingRule.Off)
            return;
        for (var master = 0; master < ArenaBattleCodec.RoleCount; master++)
        {
            Seen(viewer, master, false);
            _handoverRetries.Remove((viewer, LieutenantIdOf(master)));
        }
        // A master that comes back to the battle gets its lieutenant again at its population.
        if (_ltRetired[viewer])
        {
            _ltRetired[viewer] = false;
            _ltDown[viewer] = false;
            _ltLife[viewer] = LieutenantServerLife;
        }
    }

    public bool HasLieutenant(int participant) { lock (_gate) return _ltPresent[participant]; }

    private readonly DateTimeOffset[] _rareWindow = new DateTimeOffset[ArenaBattleCodec.RoleCount * 64];
    private readonly byte[] _rareCount = new byte[ArenaBattleCodec.RoleCount * 64];
    private int _rareLines;

    /// <summary>With lieutenants on.</summary>
    private void NoteRareEvent(int participant, int id, DateTimeOffset now)
    {
        if (_lieutenants == LieutenantTestingRule.Off || id is < 0 or >= 64 || _rareLines >= 200 && !(BattleLogSplit && id == LieutenantCallEvent) ||
            id is 9 or 10 or 11 or 12 or 13 or 14 or 17 or 18 or 25 or 26 or 31)
            return;
        var slot = participant * 64 + id;
        if (now - _rareWindow[slot] >= TimeSpan.FromSeconds(30))
        {
            _rareWindow[slot] = now;
            _rareCount[slot] = 0;
        }
        if (_rareCount[slot]++ >= 3)
            return;
        _rareLines++;
        LieutenantLog($"Arena match {Id}: p{participant} client event {id} at {LogTime(now):HH:mm:ss.fff}.");
    }
}
