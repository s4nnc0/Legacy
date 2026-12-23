using System.Buffers.Binary;
using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

/// <summary>The Life bar over a Confront field officer (<see cref="OfficerBarTestingRule"/>).</summary>
public static class OfficerLifeBars
{
    public const ushort ClientLife = 300;

    private static OfficerBarTestingRule _rule = OfficerBarTestingRule.Long;

    /// <summary>The rule of every battle launched afterwards (set once at start).</summary>
    public static void Use(OfficerBarTestingRule rule) => _rule = rule;

    public static OfficerBarTestingRule Rule => _rule;

    /// <summary>
    /// The officer prototypes (2..53) of the field groups (<see cref="CampaignUnitRole.Field"/>) whose Life is above the client's, left out
    /// when a garrison or another source uses the same prototype.
    /// </summary>
    public static IReadOnlySet<ushort> FieldOfficerPrototypes(IReadOnlyList<CampaignNpcSource> sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        var field = sources.Where(source => source.Role == CampaignUnitRole.Field && source.Prototype is >= 2 and <= 53 &&
                source.LeaderHealth > ClientLife)
            .Select(source => source.Prototype).ToHashSet();
        field.ExceptWith(sources.Where(source => source.Role != CampaignUnitRole.Field).Select(source => source.Prototype));
        return field;
    }

    /// <summary>The prototypes whose bars are short in a battle of these rules (none with the long rule or outside Confront).</summary>
    public static IReadOnlySet<ushort> ShortFor(ArenaRules rules) =>
        ArenaBattleCodec.IsStrongholdArena(rules) ? ShortFor(rules with { Mode = Game.PvpKind.Melee.BattleMode }) :
        !ArenaBattleCodec.HasOfficerLife(rules) ? new HashSet<ushort>()
        : _rule == OfficerBarTestingRule.Short ? FieldOfficerPrototypes(rules.Sources)
        : _rule == OfficerBarTestingRule.ShortAll ? AllOfficerPrototypes(rules.Sources)
        : new HashSet<ushort>();

    /// <summary>
    /// Every officer prototype (2..53) of the sources whose Life is above the client's, whatever the role: field officers, supply officers,
    /// base officers (<see cref="OfficerBarTestingRule.ShortAll"/>).
    /// </summary>
    public static IReadOnlySet<ushort> AllOfficerPrototypes(IReadOnlyList<CampaignNpcSource> sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        return sources.Where(source => source.Prototype is >= 2 and <= 53 && source.LeaderHealth > ClientLife)
            .Select(source => source.Prototype).ToHashSet();
    }

    /// <summary>World word 0 of the world's NPC records (0x1D7 + (prototype − 2) × 14) for the given prototypes.</summary>
    public static void WriteClientLife(byte[] world, IReadOnlySet<ushort> prototypes)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(prototypes);
        foreach (var prototype in prototypes)
            BinaryPrimitives.WriteUInt16BigEndian(world.AsSpan(0x1D7 + (prototype - 2) * 14), ClientLife);
    }

    /// <summary>The client's maximum of an event-29 leader or member of a short-bar prototype.</summary>
    public static ushort ClientMaximum(bool leader) => leader ? ClientLife : (ushort)(3 * ClientLife / 4);

    public static ushort Shown(ushort remaining, ushort serverMaximum, ushort clientMaximum)
    {
        if (remaining == 0 || serverMaximum <= clientMaximum)
            return remaining;
        var share = (int)Math.Ceiling(Math.Min(remaining, serverMaximum) * (double)clientMaximum / serverMaximum);
        return (ushort)Math.Clamp(share, 1, clientMaximum);
    }
}
