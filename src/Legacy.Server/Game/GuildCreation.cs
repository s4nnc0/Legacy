using Legacy.Server.Configuration;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game;

/// <summary><see cref="GuildCreationTestingRule"/>: Create Guild at a general.</summary>
public static class GuildCreation
{
    private static volatile GuildCreationTestingRule _rule = GuildCreationTestingRule.Off;

    /// <summary>The rule of every request afterwards (testing.guildCreation, set once at start in both roles).</summary>
    public static GuildCreationTestingRule Rule => _rule;

    /// <summary>The test of the hooks: false under off.</summary>
    public static bool On => _rule != GuildCreationTestingRule.Off;

    /// <summary>Sets the rule; a value outside the enum is refused and the rule stays.</summary>
    public static void Use(GuildCreationTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.guildCreation must be off or simple; the configuration gives {rule:D}.");
        _rule = rule;
    }

    /// <summary>The start line of testing.guildCreation.</summary>
    public static string StartLine() => _rule == GuildCreationTestingRule.Off
        ? "Guild creation: Off (the general's Create Guild ends with -1715)."
        : $"Guild creation: Simple (the general's Create Guild forms a guild of its one Master; names of 1 to {GuildRules.NameMaximum} printable ASCII " +
          $"characters, unique without regard to case; at most {GuildRules.MostGuilds} guilds).";

    internal const int TooManyGuilds = -1701, NameTaken = -1705, AlreadyMember = -1710, NameRefused = CityCourtyardWireCodec.GuildNameRejected,
        LeftLately = -1749, Failed = -1;

    /// <summary>0C18: 0 for a name that may be used now, else the client's code.</summary>
    internal static int CheckName(GameSessionContext session, ReadOnlySpan<byte> bytes, IGameRepository repository)
    {
        if (GuildRules.NameOf(bytes) is not { } name)
            return NameRefused;
        try
        {
            return GuildDirectory.NameTaken(repository, name) ? NameTaken : 0;
        }
        catch (Exception exception) when (Guild.IsStorageFault(exception))
        {
            Guild.Fault($"guild: Game[{session.ConnectionId}] 0C18: the guilds are not read ({exception.GetType().Name}).");
            return 0;
        }
    }

    /// <summary>0C01: the guild of its one Master, answered with its block; else the client's code.</summary>
    internal static GameProtocolResult Form(GameSessionContext session, int sequence, ReadOnlySpan<byte> bytes, byte motto, IGameRepository repository)
    {
        if (GuildRules.NameOf(bytes) is not { } name)
            return Refuse(session, sequence, NameRefused);
        GuildResult formed;
        try
        {
            GuildDirectory.Of(repository, session.CharacterId);
            formed = GuildDirectory.Write(() => GuildStore.Create(repository, new FriendKey(session.AccountId, session.CharacterId), name, motto,
                GuildRules.Capacity, GuildRules.MostGuilds, GuildRules.Wait));
        }
        catch (Exception exception) when (Guild.IsStorageFault(exception))
        {
            Guild.Fault($"guild: Game[{session.ConnectionId}] 0C01: the storage did not answer ({exception.GetType().Name}).");
            return Refuse(session, sequence, Failed);
        }
        if (formed.Outcome != GuildOutcome.Applied)
            return Refuse(session, sequence, formed.Outcome switch
            {
                GuildOutcome.AlreadyMember => AlreadyMember,
                GuildOutcome.TooManyGuilds => TooManyGuilds,
                GuildOutcome.NameTaken => NameTaken,
                GuildOutcome.NameRefused => NameRefused,
                GuildOutcome.Waiting => LeftLately,
                _ => Failed,
            });
        GuildDirectory.Take(repository, formed);
        GuildPresence.Arrived(session.CharacterId);
        if (GuildTag.On) GuildTag.Show([session.CharacterId]);
        var guild = formed.Guild!;
        Guild.Note($"guild: Game[{session.ConnectionId}] formed guild {guild.Id} (motto {motto}).");
        return new GameProtocolResult([GuildLogin.Frame(session, [], GuildWire.BuildFormed(sequence, guild.Id, guild.Name),
            new GuildDirectory.Seat(guild, guild.Member(session.CharacterId)!))]);
    }

    private static GameProtocolResult Refuse(GameSessionContext session, int sequence, int code)
    {
        Guild.Note($"guild: Game[{session.ConnectionId}] 0C01 refused with {code}.");
        return GameProtocolResult.One(CityCourtyardWireCodec.BuildGuildResult(CityCourtyardWireCodec.GuildFormRequest, sequence, code));
    }
}
