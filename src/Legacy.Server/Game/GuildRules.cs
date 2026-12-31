using System.Text;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game;

/// <summary>The rules of a guild in one place: its bounds, its ranks and its name.</summary>
public static class GuildRules
{
    /// <summary>The most characters of a guild's name.</summary>
    public const int NameMaximum = 16;

    /// <summary>The members of a new guild at most.</summary>
    public const byte Capacity = 24;

    /// <summary>The most rows of 0C05: the client's buffer holds 100 of 0x60 bytes on its stack and its loop has no bound.</summary>
    public const int HardCapacity = 100;

    /// <summary>The most guilds of a server.</summary>
    public const int MostGuilds = 50;

    public const byte Master = 1, Officer = 2, Common = 3, Deputy = 4, Interim = 5, Rookie = 6, Trial = 7;

    /// <summary>The rank a new member joins with.</summary>
    public const byte FirstRank = Trial;

    /// <summary>How long a member is on trial; then its rank reads as Rookie, and the next write of the guild stores it.</summary>
    public static readonly TimeSpan TrialPeriod = TimeSpan.FromDays(7);

    /// <summary>How long an invitation waits for the target's answer.</summary>
    public static readonly TimeSpan InviteDeadline = TimeSpan.FromSeconds(60);

    /// <summary>
    /// The invitations, answers Yes, rosters, leaves, disbands and changes of a member of one connection within
    /// <see cref="RequestWindow"/>; one more is refused.
    /// </summary>
    public const int RequestsPerWindow = 4;

    public static readonly TimeSpan RequestWindow = TimeSpan.FromSeconds(4);

    /// <summary>
    /// Whether a character that left a guild (or whose guild ended) waits <see cref="WaitingPeriod"/> before it forms or joins another.
    /// </summary>
    internal static bool WaitingRule { get; set; }

    public static readonly TimeSpan WaitingPeriod = TimeSpan.FromDays(7);

    /// <summary>The wait the storage applies: none while the rule is off.</summary>
    internal static TimeSpan Wait => WaitingRule ? WaitingPeriod : TimeSpan.Zero;

    /// <summary>The clock of memberships.</summary>
    internal static Func<DateTimeOffset> Now { get; set; } = static () => DateTimeOffset.UtcNow;

    /// <summary>Whether a rank may invite.</summary>
    public static bool MayInvite(byte rank) => rank is Master or Officer;

    /// <summary>Whether a rank may appoint, dismiss and expel.</summary>
    public static bool Commands(byte rank) => rank is Master or Deputy or Interim;

    /// <summary>Whether a member of <paramref name="own"/> rank may take the step, whomever it is about.</summary>
    public static bool May(byte own, GuildStep step, byte rank) => step switch
    {
        GuildStep.Delegate => own == Master,
        GuildStep.Appoint => Commands(own) && (rank is Trial or Rookie or Common or Officer || rank == Deputy && own != Interim),
        _ => Commands(own),
    };

    /// <summary>Whether the step may be done to a member of that rank: nobody changes the Master but by its own Delegate.</summary>
    public static bool MayBeDoneTo(byte rank, GuildStep step) => step switch
    {
        GuildStep.Dismiss => rank is Officer or Deputy or Interim,
        GuildStep.Expel => !Commands(rank),
        _ => rank != Master,
    };

    /// <summary>The place of a rank from the highest: 1, 4, 5, 2, 3, 6, 7, as the client's roster sorts them.</summary>
    public static int Place(byte rank) => rank switch
    {
        Master => 1,
        Deputy => 2,
        Interim => 3,
        Officer => 4,
        Common => 5,
        Rookie => 6,
        _ => 7,
    };

    public static byte RankAt(GuildMember member, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(member);
        var rank = member.Rank is >= Master and <= Trial ? member.Rank : Trial;
        return rank == Trial && now - member.JoinedAt >= TrialPeriod ? Rookie : rank;
    }

    /// <summary>
    /// The members of a guild as its rules read them, in the order they joined: their ranks at <paramref name="now"/> and exactly one
    /// Master.
    /// </summary>
    public static IReadOnlyList<GuildMember> Settle(IEnumerable<GuildMember> members, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(members);
        var settled = members.Select(member => member with { Rank = RankAt(member, now) })
            .OrderBy(member => member.JoinedAt).ThenBy(member => member.CharacterId).ToArray();
        if (settled.Length == 0)
            return settled;
        var master = 0;
        for (var index = 1; index < settled.Length; index++)
            if (Place(settled[index].Rank) < Place(settled[master].Rank))
                master = index;
        for (var index = 0; index < settled.Length; index++)
            if (index == master)
                settled[index] = settled[index] with { Rank = Master };
            else if (settled[index].Rank == Master)
                settled[index] = settled[index] with { Rank = Officer };
        return settled;
    }

    /// <summary>Whether <paramref name="name"/> may name a guild: 1 to 16 characters of 0x20..0x7E, no space at either end.</summary>
    public static bool ValidName(string? name) =>
        name is { Length: >= 1 and <= NameMaximum } && name[0] != ' ' && name[^1] != ' ' && name.All(static unit => unit is >= ' ' and <= '~');

    /// <summary>The name the bytes of a request give, or null when they are no valid name.</summary>
    public static string? NameOf(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length is < 1 or > NameMaximum)
            return null;
        foreach (var value in bytes)
            if (value is < 0x20 or > 0x7E)
                return null;
        var name = Encoding.ASCII.GetString(bytes);
        return ValidName(name) ? name : null;
    }

    /// <summary>
    /// The name as every packet carries it: a valid name unchanged; of any other its printable ASCII characters, at most 16, without a
    /// space at either end, or "Guild" when none is left.
    /// </summary>
    public static string WireName(string? name)
    {
        if (ValidName(name))
            return name!;
        var kept = new StringBuilder(NameMaximum);
        foreach (var unit in name ?? "")
        {
            if (kept.Length == NameMaximum)
                break;
            if (unit is > ' ' and <= '~' || (unit == ' ' && kept.Length > 0))
                kept.Append(unit);
        }
        var text = kept.ToString().TrimEnd(' ');
        return text.Length > 0 ? text : "Guild";
    }
}
