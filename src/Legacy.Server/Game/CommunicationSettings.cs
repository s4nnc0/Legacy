using System.Buffers.Binary;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game;

public static partial class CommunicationSettings
{
    /// <summary>The least time between two writes of one character.</summary>
    public const int WriteMilliseconds = 2000;

    private static volatile CommunicationSettingsTestingRule _rule = CommunicationSettingsTestingRule.Off;

    /// <summary>The rule of every request afterwards (testing.communicationSettings, set once at start in both roles).</summary>
    public static CommunicationSettingsTestingRule Rule => _rule;

    /// <summary>The test of the hooks: false under off.</summary>
    public static bool On => _rule != CommunicationSettingsTestingRule.Off;

    /// <summary>The clock in milliseconds.</summary>
    internal static Func<long> Clock { get; set; } = static () => Environment.TickCount64;

    /// <summary>The lines of requests and reads that failed: ten per ten seconds, the rest counted.</summary>
    internal static readonly FaultLineBudget Lines = new(10, TimeSpan.FromSeconds(10));

    /// <summary>Sets the rule and forgets every held character; a value outside the enum is refused and the rule stays.</summary>
    public static void Use(CommunicationSettingsTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.communicationSettings must be off or retail; the configuration gives {rule:D}.");
        _rule = rule;
        Reset();
    }

    /// <summary>The start line of testing.communicationSettings.</summary>
    public static string StartLine() => _rule == CommunicationSettingsTestingRule.Off
        ? "Communication settings: Off (0322 answered empty, the client opens no window; 0323 reaches no handler; no stored setting changes a line)."
        : "Communication settings: Retail (0322 the stored block, 0323 saves it, one write per character in " +
          $"{WriteMilliseconds / 1000} s; Contact Receive All, Group, Friend or Nothing decides whose say, shout, tell, emote line, friend " +
          "request and party invitation arrive; Away: a tell arrives and 6A08 kind 2 goes back, \"In action\" in the friend list; the " +
          "Friend Message in 6901, the Invite Message in 6B01, the Self-Introduction in 0312 and 0313).";

    /// <summary>
    /// Every packet of a Game connection with a character: the first one asks for its settings (<see cref="Entered"/>); 0322 and 0323 are
    /// answered here.
    /// </summary>
    public static bool TryProcess(GameSessionContext session, ReadOnlySpan<byte> packet, IGameRepository repository, out GameProtocolResult result)
    {
        ArgumentNullException.ThrowIfNull(session);
        result = GameProtocolResult.None;
        if (!On || packet.Length < 6 || session.AccountId <= 0 || session.CharacterId <= 0)
            return false;
        ArgumentNullException.ThrowIfNull(repository);
        if (session.CommunicationCharacterId != session.CharacterId)
            Entered(session, repository);
        switch (BinaryPrimitives.ReadUInt16BigEndian(packet))
        {
            case CommunicationSettingsWire.Open when packet.Length == 6:
                result = Open(session, BinaryPrimitives.ReadInt32BigEndian(packet[2..]), repository);
                return true;
            case CommunicationSettingsWire.Save:
                result = Save(session, packet, repository);
                return true;
            default:
                return false;
        }
    }

    private static GameProtocolResult Open(GameSessionContext session, int sequence, IGameRepository repository)
    {
        CommunicationValues values;
        try
        {
            values = CommunicationSettingsStore.Of(repository, new FriendKey(session.AccountId, session.CharacterId)) ?? CommunicationValues.Default;
        }
        catch (Exception exception) when (!CharacterInfoRecord.IsFatal(exception))
        {
            Fault($"communication: Game[{session.ConnectionId}] 0322: the settings are not read ({exception.GetType().Name}).");
            return GameProtocolResult.One(FriendsWire.BuildResult(sequence, CityMainCommands.UnableToProcess));
        }
        // A read at the login that failed is made good here.
        Publish(session.CharacterId, values, replace: false, repository);
        ConsoleLog.Info($"communication: Game[{session.ConnectionId}] settings opened ({Describe(values)}).");
        return GameProtocolResult.One(CommunicationSettingsWire.BuildOpen(sequence, values));
    }

    private static GameProtocolResult Save(GameSessionContext session, ReadOnlySpan<byte> packet, IGameRepository repository)
    {
        if (!CommunicationSettingsWire.TryReadSave(packet, out var values))
            return NotSaved(session, $"({packet.Length} bytes) is no [seq][442][442][block]");
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        if (HeldValues(session.CharacterId) == values)
            return GameProtocolResult.One(CommunicationSettingsWire.BuildSaved(sequence));
        if (!AdmitWrite(session.CharacterId))
            return NotSaved(session, $"within {WriteMilliseconds} ms of the last write");
        CommunicationSettingsOutcome outcome;
        try
        {
            outcome = CommunicationSettingsStore.Save(repository, new FriendKey(session.AccountId, session.CharacterId), values);
        }
        catch (Exception exception) when (!CharacterInfoRecord.IsFatal(exception))
        {
            return NotSaved(session, $"is not written ({exception.GetType().Name})");
        }
        if (outcome is not (CommunicationSettingsOutcome.Applied or CommunicationSettingsOutcome.Unchanged))
            return NotSaved(session, $"is not written ({outcome})");
        Publish(session.CharacterId, values, replace: true, repository);
        ConsoleLog.Info($"communication: Game[{session.ConnectionId}] settings saved ({Describe(values)}).");
        return GameProtocolResult.One(CommunicationSettingsWire.BuildSaved(sequence));
    }

    /// <summary>
    /// 0A04 [0][0xFFFF1514]: sequence 0 ends the running task (the 0323 of the client keeps no latch); the settings stay as they were.
    /// </summary>
    private static GameProtocolResult NotSaved(GameSessionContext session, string why)
    {
        Fault($"communication: Game[{session.ConnectionId}] 0323 {why}; the settings stay.");
        return GameProtocolResult.One(FriendsWire.BuildResult(0, CityMainCommands.UnableToProcess));
    }

    private static string Describe(CommunicationValues values) =>
        $"contact {values.Contact}, away {(values.Away ? 1 : 0)}, invite {(values.Invite ? 1 : 0)}, texts {values.SelfIntroduction.Length}/" +
        $"{values.InviteMessage.Length}/{values.FriendMessage.Length} characters";

    /// <summary>
    /// <paramref name="result"/>, the own 0312, with the character's Contact, Away, Invite and Self-Introduction; a read that fails leaves
    /// the record as it was, with one WARN line.
    /// </summary>
    internal static GameProtocolResult WithOwn(GameSessionContext session, GameProtocolResult result, IGameRepository repository)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(result);
        try
        {
            CommunicationSettingsWire.WriteRecord(result.Frames[0].Packets[0], ValuesOf(repository, session.AccountId, session.CharacterId), own: true);
        }
        catch (Exception exception) when (!CharacterInfoRecord.IsFatal(exception))
        {
            Fault($"communication: Game[{session.ConnectionId}] 0312: the settings are not read ({exception.GetType().Name}); the record goes out without them.");
        }
        return result;
    }

    /// <summary>The settings held for the character, else one storage read; an exception of the storage reaches the caller.</summary>
    internal static CommunicationValues ValuesOf(IGameRepository repository, int accountId, int characterId) =>
        HeldValues(characterId) ?? CommunicationSettingsStore.Of(repository, new FriendKey(accountId, characterId)) ?? CommunicationValues.Default;

    /// <summary>The Friend Message of the asker for its 6901 (empty: the question without a message).</summary>
    internal static byte[] FriendMessageOf(int characterId) =>
        On && HeldValues(characterId) is { } values ? CommunicationText.Bytes(values.FriendMessage, CommunicationValues.MessageBytes) : [];

    /// <summary>The Invite Message of the inviter for its 6B01.</summary>
    internal static byte[] InviteMessageOf(int characterId) =>
        On && HeldValues(characterId) is { } values ? CommunicationText.Bytes(values.InviteMessage, CommunicationValues.MessageBytes) : [];

    /// <summary>Whether the character set itself Away; false while its settings are not read.</summary>
    internal static bool IsAway(int characterId) => On && HeldValues(characterId) is { Away: true };

    /// <summary>
    /// The answer to a tell that was delivered (or kept for its character): 6A08 kind 2 when that character is Away, else nothing.
    /// </summary>
    internal static GameProtocolResult TellAnswer(GameSessionContext session, int target)
    {
        ArgumentNullException.ThrowIfNull(session);
        return target != session.CharacterId && IsAway(target) ? GameProtocolResult.One(TownChat.BuildTell(0, TownChat.TellUnable, [], [])) : GameProtocolResult.None;
    }

    private static void Fault(string line)
    {
        if (Lines.Admit(line) is { } admitted)
            ConsoleLog.Warning(admitted);
    }
}
