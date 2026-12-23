using Legacy.Server.Domain;
using Legacy.Server.Game.Scenario;

namespace Legacy.Server.Battle.Scenario;

public static class PveDamage
{
    public const int NpcDefaultPower = ArenaMatch.NpcStatsDefaultPower;

    /// <summary>The first and last ACTT set a female character moves one further in (weapon row byte 18).</summary>
    public const int FirstGenderedSet = 69, LastGenderedSet = 172;

    /// <summary>The player's side of the hits: Attack, Defense, the ACTT set of its moves and the Officer whose bonus counts.</summary>
    public readonly record struct Fighter(int Attack, int Defense, int ActionSet, byte Officer, int AttackBonus, int DefenseBonus);

    /// <summary>A group's side: its row, Attack, Defense and the ACTT sets of its leader and of its members (−1 unknown).</summary>
    public readonly record struct Group(int Row, int Attack, int Defense, int LeaderSet, int MemberSet);

    public static Fighter? FighterOf(ushort weapon, byte gender, WeaponInstance? copy, byte officer, int temperAttack = 0, int temperDefense = 0,
        ushort specialItem = 0)
    {
        if (!BattleWeaponStats.TryGet(weapon, out var attack, out var defense))
            return null;
        var basic = WeaponBasicStats.InBattle ? WeaponBasicStats.LineOf(copy) : GearStatLine.Zero;
        var stat = OfficerBonus.StatOf(officer);
        var bonus = OfficerBonus.SizeOf(stat);
        var attackBonus = stat == 0 ? bonus : 0;
        var defenseBonus = stat == 2 ? bonus : 0;
        return new Fighter(attack + temperAttack + basic.Attack + BattleSpecialItems.Attack(specialItem) + attackBonus,
            defense + temperDefense + basic.Defense + BattleSpecialItems.Defense(specialItem) + defenseBonus,
            ActionSetOf(weapon, gender), officer, attackBonus, defenseBonus);
    }

    /// <summary>
    /// The ACTT set of a weapon's moves for a character: the row's byte 18, one further for a female one in 69..172; −1 unknown.
    /// </summary>
    public static int ActionSetOf(ushort weapon, byte gender)
    {
        if (!NpcStatTable.TryGetWeapon(weapon, out _, out var set))
            return -1;
        return set is >= FirstGenderedSet and <= LastGenderedSet && gender == 1 ? set + 1 : set;
    }

    public static Group? GroupOf(ushort leader, ushort member, int force)
    {
        if (!NpcStatTable.IsForceModel(leader))
            return null;
        var row = NpcStatTable.RowOf(leader, force);
        if (!NpcStatTable.TryGetRow(row, out var attack, out var defense, out var leaderSet))
            return null;
        var memberSet = NpcStatTable.TryGetRow(NpcStatTable.RowOf(member, force), out _, out _, out var set) ? set : -1;
        return new Group(row, attack, defense, leaderSet, memberSet);
    }

    /// <summary>The power of the player's reported move in its set.</summary>
    public static int PlayerPowerOf(int set, ClientHitDetail? hit)
    {
        if (hit is not { } detail || set < 0)
            return -1;
        if (detail.AttackId >= ClientHitDetail.NoAttack && detail.Motion < 150)
            return -1;
        return BattleMusouPower.Of(set, detail);
    }

    /// <summary>The power of an NPC's reported move in its set.</summary>
    public static int NpcPowerOf(int set, ClientHitDetail? hit)
    {
        var power = hit is { } detail && set >= 0 ? BattleMusouPower.Of(set, detail) : -1;
        return power > 0 ? power : NpcDefaultPower;
    }

    /// <summary>A player's hit on a soldier in the client's Life scale.</summary>
    public static int PlayerOnNpc(int attack, int defense, int power, int life, int maximum)
    {
        if (power <= 0)
            return 0;
        var hit = Math.Max(1, (int)Math.Min(int.MaxValue, Math.Floor(BattleDamage.CorrectedAttack(Math.Max(0, attack)) / Math.Max(1, defense) * power)));
        return BattleDamage.AfterLife(hit, life, maximum);
    }

    /// <summary>A soldier's hit on a player in the client's Life scale.</summary>
    public static int NpcOnPlayer(int attack, int defense, int power, int life, int maximum) =>
        BattleDamage.AfterLife(BattleDamage.Physical(Math.Max(0, attack), defense, power > 0 ? power : NpcDefaultPower), life, maximum);

    /// <summary>
    /// A hit in the client's Life scale carried to the server's: ⌈client × server maximum / client maximum⌉ when that is above.
    /// </summary>
    public static int ToServer(int client, int serverMaximum, int clientMaximum) =>
        client <= 0 ? 0
        : serverMaximum > clientMaximum && clientMaximum > 0
            ? (int)Math.Min(int.MaxValue, ((long)client * serverMaximum + clientMaximum - 1) / clientMaximum)
            : client;
}
