using System.Buffers.Binary;
using Legacy.Server.Battle;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Game.Scenario;
using Legacy.Server.Persistence;
using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

public static class PlayerStatus
{
    /// <summary>The request and its answer.</summary>
    public const ushort Opcode = 0x0313;

    /// <summary>The requests a connection may make at once, given back over <see cref="WindowMilliseconds"/>.</summary>
    public const int RequestsAtOnce = 5, WindowMilliseconds = 5000;

    /// <summary>The places of the record in the reply (record +n is byte 12 + n).</summary>
    internal const int BodyOffset = 12, OriginOffset = 32, NameOffset = 72, GoldOffset = CharacterInfoRecord.GoldOffset,
        PaydayOffset = RetailProgressPackets.PaydayOffset, FameOffset = RetailProgressPackets.FameOffset, OreOffset = OreSupply.CharacterInfoOffset;

    private const int RequestLength = 10;

    private static volatile PlayerStatusTestingRule _rule = PlayerStatusTestingRule.Off;

    private static readonly SessionAllowance Allowance = new(RequestsAtOnce, WindowMilliseconds);

    /// <summary>The rule of every request afterwards (testing.playerStatus, set once at start in both roles).</summary>
    public static PlayerStatusTestingRule Rule => _rule;

    /// <summary>The test of the hooks: false under off.</summary>
    public static bool On => _rule != PlayerStatusTestingRule.Off;

    /// <summary>The clock in milliseconds.</summary>
    internal static Func<long> Clock { get; set; } = static () => Environment.TickCount64;

    /// <summary>The lines of requests that failed: ten per ten seconds, the rest counted.</summary>
    internal static readonly FaultLineBudget Lines = new(10, TimeSpan.FromSeconds(10));

    internal static Action? ReadProbe { get; set; }

    /// <summary>Sets the rule; a value outside the enum is refused and the rule stays.</summary>
    public static void Use(PlayerStatusTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.playerStatus must be off or retail; the configuration gives {rule:D}.");
        _rule = rule;
    }

    /// <summary>The start line of testing.playerStatus.</summary>
    public static string StartLine() => _rule == PlayerStatusTestingRule.Off
        ? "Player status: Off (no row 53 Status on another player; 0313 reaches no handler)."
        : "Player status: Retail (row 53 Status leads the menu on another player; 0313 is answered with that player's record: name, origin, " +
          "Honor, Officer, Status, title, domestic skills, and Away, Invite and Self-Introduction under testing.communicationSettings; " +
          $"never its gold; {RequestsAtOnce} requests in {WindowMilliseconds / 1000} s per connection).";

    /// <summary>The warning of a configuration without a menu on another player; null when there is one.</summary>
    public static string? Warning() => On && !Friends.On && !Party.On
        ? "Player status: Retail has no effect: neither testing.friends nor testing.party is retail, so there is no menu on another player."
        : null;

    /// <summary>
    /// A 0313 of the client's length, while the menu on another player exists; false leaves the packet to the town handlers.
    /// </summary>
    public static bool TryProcess(GameSessionContext session, ReadOnlySpan<byte> packet, IGameRepository repository, out GameProtocolResult result)
    {
        ArgumentNullException.ThrowIfNull(session);
        result = GameProtocolResult.None;
        if (!On || !(Friends.On || Party.On) || packet.Length != RequestLength || session.AccountId <= 0 || session.CharacterId <= 0 ||
            BinaryPrimitives.ReadUInt16BigEndian(packet) != Opcode)
            return false;
        ArgumentNullException.ThrowIfNull(repository);
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        var body = BinaryPrimitives.ReadInt32BigEndian(packet[6..]);
        result = GameProtocolResult.One(Answer(session, sequence, body, repository));
        return true;
    }

    private static byte[] Answer(GameSessionContext session, int sequence, int body, IGameRepository repository)
    {
        if (!Allowance.Admit(session, Clock()))
            return Refuse(session, sequence, CityMainCommands.UnableToProcess, $"over {RequestsAtOnce} requests in {WindowMilliseconds / 1000} s");
        if (Other(session, body) is not { } peer)
            return Refuse(session, sequence, Friends.NotFound, "no other player's body of the scene");
        byte[] reply;
        try
        {
            if (PeerRecords.Reader(repository).GetCharacter(peer.AccountId, peer.CharacterId) is not { } character)
                return Refuse(session, sequence, Friends.NotFound, "a character that is not stored");
            reply = Build(sequence, body, character, repository);
        }
        catch (Exception exception) when (!CharacterInfoRecord.IsFatal(exception))
        {
            return Refuse(session, sequence, CityMainCommands.UnableToProcess, $"not read ({exception.GetType().Name})");
        }
        ReadProbe?.Invoke();
        // The body must still stand there: a record of a body the client has let go of has no entity to show.
        if (Other(session, body) != peer)
            return Refuse(session, sequence, Friends.NotFound, "the body left during the read");
        ConsoleLog.Info($"Game[{session.ConnectionId}] Status of Game[{peer.ConnectionId}] (body 0x{body:X}).");
        return reply;
    }

    /// <summary>The other player whose body it is, in the asker's own scene and only while the asker stays in it.</summary>
    private static ScenePresence.ChatPeer? Other(GameSessionContext session, int body) =>
        session.PendingSceneKey == 0 && ScenePresence.PeerInScene(session, body, out _, out var self) is { } peer &&
        self is { } own && own.SceneKey == peer.SceneKey && peer.CharacterId != session.CharacterId ? peer : null;

    private static byte[] Refuse(GameSessionContext session, int sequence, int code, string why)
    {
        if (Lines.Admit($"Game[{session.ConnectionId}] 0313 refused with 0x{code:X8}: {why}.") is { } admitted)
            ConsoleLog.Info(admitted);
        return FriendsWire.BuildResult(sequence, code);
    }

    internal static byte[] Build(int sequence, int body, Character character, IGameRepository repository)
    {
        ArgumentNullException.ThrowIfNull(character);
        byte[] reply;
        if (ProgressionRules.Retail)
        {
            var shown = ProgressSnapshot.Read(repository, character.AccountId, character.Id);
            reply = RetailProgressPackets.BuildCharacterRecord(sequence, shown with
            {
                DomesticBonuses = OfficerBonus.WithDomestic(shown.DomesticBonuses,
                    OfficerBonus.OfficerFor(shown, repository, character.AccountId, character.Id)),
            });
        }
        else
        {
            reply = CityMainCommands.BuildCharacterRecord(sequence);
            if (CharacterInfoRecord.FillsGold && SupportEffects.Total && repository is IArenaRecordRepository records)
                BinaryPrimitives.WriteInt32BigEndian(reply.AsSpan(CharacterHonorTotal.HonorOffset), CharacterHonorTotal.Shown(
                    CharacterHonorTotal.CountedModes.Sum(mode => (long)(records.GetArenaRecord(character.AccountId, character.Id, mode)?.Honor ?? 0))));
        }
        BinaryPrimitives.WriteUInt16BigEndian(reply, Opcode);
        BinaryPrimitives.WriteInt32BigEndian(reply.AsSpan(BodyOffset), body);
        // What the window does not draw stays with its owner, whatever the record above carried.
        BinaryPrimitives.WriteInt32BigEndian(reply.AsSpan(GoldOffset), 0);
        BinaryPrimitives.WriteUInt16BigEndian(reply.AsSpan(PaydayOffset), 0);
        BinaryPrimitives.WriteUInt16BigEndian(reply.AsSpan(FameOffset), 0);
        reply[OreOffset] = 0;
        BinaryPrimitives.WriteUInt16BigEndian(reply.AsSpan(OriginOffset), FriendBlocks.AnswerOrigin(character.Origin));
        FriendBlocks.AnswerName(character.Name).CopyTo(reply, NameOffset);
        CommunicationSettingsWire.WriteRecord(reply, CommunicationSettings.On
            ? CommunicationSettings.ValuesOf(repository, character.AccountId, character.Id) : CommunicationValues.Default, own: false);
        return reply;
    }
}
