using Legacy.Server.Game;

namespace Legacy.Server.Battle;

/// <summary>
/// The fill-in AI officers of a Melee Confront (<see cref="Configuration.FillInTestingRule"/>): the main places p0..p7 that no player
/// takes.
/// </summary>
public static class FillInOfficers
{
    /// <summary>The owner is chosen this long after the last population (apart from the moment of a load).</summary>
    public static readonly TimeSpan HandoverDelay = TimeSpan.FromSeconds(20);

    /// <summary>A refused event 30 is sent again after this.</summary>
    public static readonly TimeSpan RetryInterval = TimeSpan.FromMilliseconds(500);

    /// <summary>At most this many repeats of a refused event 30 per place, receiver and owner.</summary>
    public const int MaximumRetries = 10;

    /// <summary>The largest object id event 32 may carry.</summary>
    public const ushort MaximumObject = 0x2FF;

    private static readonly string[] DefaultNames =
        ["Xiahou Bang", "Liu Ren", "Cao Wenming", "Zhang Ling", "Sima Quan", "Zhao Jian", "Dian Shang", "Zhuge Tang"];

    public static string DefaultName(int place) =>
        place >= 0 && place < DefaultNames.Length ? DefaultNames[place] : $"participant {place}";

    /// <summary>The empty places of a battle that get fill-ins (none outside a Melee Confront with a player on each team).</summary>
    public static int[] Seats(IReadOnlyList<ArenaParticipant> participants, ArenaRules rules,
        IReadOnlyList<CampaignMeleeObject> objects) => Seats(participants, rules, objects, out _);

    /// <summary>
    /// The places 0..7 that no participant takes, in index order, when the battle is a Melee Confront (mode 1 with the Confront world) and
    /// each team has a player.
    /// </summary>
    public static int[] Seats(IReadOnlyList<ArenaParticipant> participants, ArenaRules rules,
        IReadOnlyList<CampaignMeleeObject> objects, out string reason)
    {
        ArgumentNullException.ThrowIfNull(participants);
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(objects);
        if (rules.Mode != PvpKind.Melee.BattleMode || !ArenaBattleCodec.HasOfficerLife(rules))
        {
            reason = $"battle mode {rules.Mode} variant {rules.Variant} is not a Melee Confront";
            return [];
        }
        if (objects.Count != ArenaBattleCodec.RoleCount)
        {
            reason = $"{objects.Count} player objects";
            return [];
        }
        var taken = new bool[ArenaBattleCodec.RoleCount];
        var teams = new bool[2];
        foreach (var participant in participants)
        {
            if (participant.Index is < 0 or >= ArenaBattleCodec.RoleCount) continue;
            taken[participant.Index] = true;
            teams[participant.Team] = true;
        }
        if (!teams[0] || !teams[1])
        {
            reason = "a team has no player";
            return [];
        }
        var seats = new List<int>(ArenaBattleCodec.RoleCount);
        for (var place = 0; place < ArenaBattleCodec.RoleCount; place++)
            if (!taken[place] && objects[place] is { Placeholder: false, ObjectId: <= MaximumObject })
                seats.Add(place);
        reason = seats.Count == 0 ? "every place is a player's" : "";
        return seats.ToArray();
    }

    public static int DriverOf(int seat, ReadOnlySpan<bool> eligible, ReadOnlySpan<bool> down)
    {
        var fallen = -1;
        for (var participant = 0; participant < eligible.Length && participant < ArenaBattleCodec.RoleCount; participant++)
        {
            if (participant == seat || participant % 2 != seat % 2 || !eligible[participant]) continue;
            if (participant >= down.Length || !down[participant]) return participant;
            if (fallen < 0) fallen = participant;
        }
        return fallen;
    }
}
