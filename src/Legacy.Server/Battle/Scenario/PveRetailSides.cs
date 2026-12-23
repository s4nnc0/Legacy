using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Game.Scenario;
using Legacy.Server.Persistence;

namespace Legacy.Server.Battle.Scenario;

internal sealed class PveRetailSides
{
    /// <summary>The Force of team 2.</summary>
    internal const byte NeutralForce = 29;

    /// <summary>The last Force a group of these battles is judged in.</summary>
    internal const byte LastForce = 29;

    /// <summary>
    /// The temper record of participant 0 in the 02:06: the head (33), the participant record, the configuration, then the world at 0x10 +
    /// 13 × 0 the weapon id and its eleven bytes.
    /// </summary>
    internal const int TemperRecordOffset = 33 + 2 + TutorialBattleBootstrapCodec.ParticipantLength + 2 + TutorialBattleBootstrapCodec.ConfigurationLength +
        2 + 0x10 + 2;

    private readonly TutorialRetailDamage _sides;
    private readonly int[] _levels = new int[5];

    private PveRetailSides(TutorialRetailDamage sides, WeaponTemperRecord temper)
    {
        _sides = sides;
        Temper = temper;
    }

    /// <summary>The temper record the client holds for the player (zero when the bootstrap carries none).</summary>
    public WeaponTemperRecord Temper { get; }

    /// <summary>The Forces of configuration wire 0 (team 0) and 6 (team 1).</summary>
    public byte FirstForce => _sides.FirstForce;
    public byte SecondForce => _sides.SecondForce;

    /// <summary>
    /// The player's side now: the bootstrap's (weapon, Basic, special item, the Officer's bonus once) and the battle's Attack and Defense
    /// levels × the record's gains.
    /// </summary>
    public PveDamage.Fighter Player => _sides.Player with
    {
        Attack = _sides.Player.Attack + LevelOf(TemperStat.Attack) * Temper.AttackGain,
        Defense = _sides.Player.Defense + LevelOf(TemperStat.Defense) * Temper.DefenseGain,
    };

    public static PveRetailSides? Of(ReadOnlySpan<byte> bootstrap, Character character, byte officer, Func<ushort, ushort> loadDataBase)
    {
        if (TutorialRetailDamage.Of(bootstrap, character, officer, loadDataBase) is not { } sides)
            return null;
        var record = bootstrap.Slice(TemperRecordOffset, WeaponTemperRecord.Length);
        return new PveRetailSides(sides, new WeaponTemperRecord(record[0], record[1], record[2], record[3], record[4], record[5], record[6], record[7],
            record[8], record[9], record[10]));
    }

    public static PveRetailSides? For(byte[] bootstrap, Character character, IGameRepository repository, int accountId, int characterId, string battle)
    {
        ArgumentNullException.ThrowIfNull(bootstrap);
        ArgumentNullException.ThrowIfNull(character);
        ArgumentNullException.ThrowIfNull(repository);
        try
        {
            return Of(bootstrap, character, TutorialRetailDamage.OfficerFor(repository, accountId, characterId, character.Force), TutorialRetailDamage.LoadDataBaseOf);
        }
        catch (Exception exception) when (!Game.PeerCompanions.IsFatal(exception))
        {
            ConsoleLog.Warning($"{battle} hits: the sides of character {characterId} were not taken ({exception.GetType().Name}: " +
                $"{exception.Message.Split('\n')[0].Trim()}); every hit 400 / 120 unchanged.");
            return null;
        }
    }

    /// <summary>The team of an authored object; −1 at 0x300 and above.</summary>
    public static int TeamOf(ushort authoredObject) =>
        authoredObject <= 0xFF ? 0 : authoredObject <= 0x1FF ? 1 : authoredObject <= 0x2FF ? 2 : -1;

    /// <summary>The Force a group of <paramref name="authoredObject"/> is judged in; −1 without a team.</summary>
    public int ForceOf(ushort authoredObject) => TeamOf(authoredObject) switch
    {
        0 => FirstForce,
        1 => SecondForce,
        2 => NeutralForce,
        _ => -1,
    };

    public PveDamage.Group? GroupOf(ushort prototype, ushort authoredObject, out string why)
    {
        var force = ForceOf(authoredObject);
        if (force < 0)
        {
            why = $"object {authoredObject} has no team";
            return null;
        }
        if (force > LastForce)
        {
            why = $"Force {force} is outside 0..{LastForce}";
            return null;
        }
        if (!_sides.ModelsOf(prototype, out var leader, out var member) || PveDamage.GroupOf(leader, member, force) is not { } group)
        {
            why = $"prototype {prototype} has no Force row";
            return null;
        }
        why = "";
        return group;
    }

    /// <summary>
    /// The body's own maximum on the client, its team at morale 2 (×1): the base for the leader, ⌊3 × base / 4⌋ for a member; 0 unknown.
    /// </summary>
    public ushort ClientMaximumOf(ushort prototype, bool leader) => _sides.ClientMaximumOf(prototype, leader);

    /// <summary>The battle's level of a stat (0 at the bootstrap).</summary>
    public int LevelOf(TemperStat stat) => stat is >= TemperStat.Life and <= TemperStat.Defense ? _levels[stat - TemperStat.Life] : 0;

    /// <summary>
    /// The level the client now holds for <paramref name="stat"/> (the caller applies an upgrade the client was sent): taken when it is
    /// 0..min(cap, 5) of the record the client holds.
    /// </summary>
    public bool TrySetLevel(TemperStat stat, int level)
    {
        if (stat is < TemperStat.Life or > TemperStat.Defense || level < 0 || level > Math.Min((int)Temper.CapOf(stat), WeaponTemperRecord.MaximumLevel))
            return false;
        _levels[stat - TemperStat.Life] = level;
        return true;
    }

    /// <summary>The line of the battle's start.</summary>
    public string Describe() =>
        $"the player Attack {Player.Attack}, Defense {Player.Defense} ({OfficerBonus.Describe(Player.Officer)}), moves of set {Player.ActionSet}, " +
        $"temper record {Convert.ToHexString(Temper.ToArray())}; Forces {FirstForce} / {SecondForce} / {NeutralForce} (teams 0 / 1 / 2)";
}
