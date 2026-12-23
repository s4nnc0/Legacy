using System.Buffers.Binary;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game;

public static class CharacterInfoRecord
{
    /// <summary>Record +8 at byte 12 of the reply: the Gold row's u32, big-endian.</summary>
    public const int GoldOffset = 20;

    /// <summary>The rule of every 03:12.</summary>
    public static CharacterInfoTestingRule Rule { get; private set; } = CharacterInfoTestingRule.Empty;

    /// <summary>The test of the hook: false under empty.</summary>
    public static bool FillsGold => Rule == CharacterInfoTestingRule.Gold;

    public static void Use(CharacterInfoTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.characterInfo must be empty or gold; the configuration gives {rule:D}.");
        Rule = rule;
    }

    /// <summary>The start line's text.</summary>
    public static string StartLine(CharacterInfoTestingRule rule) =>
        $"Character Info: {rule} (" + (rule == CharacterInfoTestingRule.Gold
            ? "03:12 carries the character's gold at record +8, reply bytes 20..23, " +
              "read from the storage at every opening of the panel, the balance the Merchant's catalog shows; a failed read " +
              "sends the record unchanged with one WARN line"
            : "03:12 carries the entity 0x100 and zeros; the panel's Gold row shows 0") + ").";

    public static byte[] Build(int sequence, long? gold)
    {
        var reply = CityMainCommands.BuildCharacterRecord(sequence);
        if (OreSupply.Infinite) reply[OreSupply.CharacterInfoOffset] = OreSupply.Held;
        if (gold is { } value)
            BinaryPrimitives.WriteUInt32BigEndian(reply.AsSpan(GoldOffset), (uint)Math.Clamp(value, 0, CharacterEconomy.MaximumGold));
        return reply;
    }

    /// <summary>
    /// The reply for <paramref name="session"/>'s character: one storage read (the economy, as the Merchant's catalog reads it), one log
    /// line.
    /// </summary>
    public static byte[] Build(GameSessionContext session, int sequence, IGameRepository repository)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(repository);
        CharacterEconomy? economy;
        try
        {
            economy = repository is ICharacterEconomyRepository economies ? economies.GetEconomy(session.AccountId, session.CharacterId) : null;
        }
        catch (Exception exception) when (!IsFatal(exception))
        {
            ConsoleLog.Warning($"Game[{session.ConnectionId}] Character Info: the gold was not read ({exception.GetType().Name}: " +
                $"{exception.Message.Split('\n')[0].Trim()}); the record goes out unchanged, Gold 0.");
            return Build(sequence, null);
        }
        ConsoleLog.Info(economy is null
            ? $"Game[{session.ConnectionId}] Character Info: no economy for character {session.CharacterId}; Gold 0."
            : $"Game[{session.ConnectionId}] Character Info: gold {economy.Gold} at record +8.");
        return Build(sequence, economy?.Gold);
    }

    /// <summary>The exceptions the packet boundary never keeps, anywhere in the chain.</summary>
    internal static bool IsFatal(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is OperationCanceledException or ObjectDisposedException or OutOfMemoryException or InsufficientExecutionStackException)
                return true;
            if (current is AggregateException aggregate)
                return aggregate.InnerExceptions.Any(IsFatal);
        }
        return false;
    }
}
