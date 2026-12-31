using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Text;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;
using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

/// <summary><see cref="TownChatTestingRule"/>: the town chat lines of the client's context 0.</summary>
public static partial class TownChat
{
    /// <summary>The context-0 requests: say, shout, tell and reply.</summary>
    public const ushort SayRequest = 0x0501, ShoutRequest = 0x0504, TellRequest = 0x0506;

    /// <summary>Another player's say, shout and tell.</summary>
    public const ushort SayHeard = 0x6A01, ShoutHeard = 0x6A04, TellHeard = 0x6A08;

    /// <summary>The client's own shout: sequence, u32 0, the channel byte 0, the text.</summary>
    public const ushort OwnShout = 0x0504;

    /// <summary>The bytes of a name the parsers keep.</summary>
    public const int NameBytes = 30;

    /// <summary>The bytes of a text the parsers keep.</summary>
    public const int TextBytes = 0x21C;

    public const ushort TellLine = 0, TellUnknown = 1, TellUnable = 2;

    /// <summary>Characters whose name bytes are kept for the tell lookup.</summary>
    public const int RememberedNames = 4096;

    /// <summary>The origins sent in a line's origin field: the client's creation range.</summary>
    public const ushort FirstOrigin = 1, LastOrigin = 59;

    /// <summary>Characters one tell reads at most to learn names the lookup does not hold yet.</summary>
    public const int TellReads = ScenePresence.MaximumPeersPerScene;

    private static readonly ConcurrentDictionary<(int Account, int Character), Known> Names = new();

    /// <summary>A name the tell lookup holds, with the origin and the server id its suffix comes from (<see cref="NameOrigin"/>).</summary>
    private sealed record Known(byte[] Name, short Origin, byte ServerId);

    private static Known KnownOf(Character character) => new(Encoding.UTF8.GetBytes(character.Name), character.Origin, character.ServerId);

    /// <summary>The lines of requests left unanswered: ten per ten seconds, the rest counted.</summary>
    internal static readonly FaultLineBudget Lines = new(10, TimeSpan.FromSeconds(10));

    /// <summary>The clock of the town-wide shout's bounds in milliseconds.</summary>
    internal static Func<long> Clock { get; set; } = static () => Environment.TickCount64;

    private static volatile TownChatTestingRule _rule = TownChatTestingRule.Echo;

    public static TownChatTestingRule Rule => _rule;

    /// <summary>The first test of the hook: false under echo.</summary>
    public static bool Retail => _rule == TownChatTestingRule.Retail;

    public static void Use(TownChatTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.townChat must be echo or retail; the configuration gives {rule:D}.");
        _rule = rule;
        Names.Clear();
    }

    /// <summary>The start line's text.</summary>
    public static string StartLine() =>
        $"Town chat: {_rule} (" + (Retail
            ? "0501 say: nothing back, the client printed it and drew its own balloon; 6A01 to every other player " +
              "of the speaker's Generic scene with the speaker's peer id, its bare name and its origin (the client writes " +
              $"\"name.suffix\" itself; an origin outside {FirstOrigin}..{LastOrigin} keeps the 03:0F name with " +
              "origin 0) and the text, drawn over that body; 0504 shout: 0504 back to the speaker " +
              "(no local print in town), 6A04 to the others of its Generic scene with its peer id and to every other body " +
              "of every Generic scene with id 0 (the line without a balloon), at most " +
              $"{ScenePresence.TownShoutsAtOnce} at once and one more every {ScenePresence.TownShoutMilliseconds} ms for a " +
              $"connection and {ScenePresence.TownShoutsPerSecond} a second for the town (past them its own scene only); " +
              "0506 tell and reply: 6A08 kind 0 to the named character's " +
              "connection (the name alone or followed by '.' and a suffix, any case; the speaker's peer id when both share a " +
              "Generic scene, else 0), 6A08 kind 1 with id 0 to the speaker when no open connection holds that name, 6A08 kind 2 " +
              $"with id 0 when the names held and {TellReads} character reads do not decide it; names up to {NameBytes} bytes, " +
              $"texts up to {TextBytes}, a request that is not the client's shape unanswered"
            : "0501 is answered with 0504 \"[character id] text\" and pushed as 0504 \"name: text\" to the others of the scene, " +
              "whose client draws it over its own body; 0504 shout, 0506 " +
              "tell and the other chat requests reach no handler") + ").";

    /// <summary>
    /// Under retail, 0501, 0504 and 0506 of a logged-in Game connection (while the server shows other players): the request is answered
    /// here and reaches no other handler.
    /// </summary>
    public static bool TryProcess(GameSessionContext session, ReadOnlySpan<byte> packet, IGameRepository repository,
        out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (!Retail)
            return false;
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(repository);
        if (packet.Length < 2 || !ScenePresence.Enabled || session.AccountId <= 0 || session.CharacterId <= 0)
            return false;
        var opcode = BinaryPrimitives.ReadUInt16BigEndian(packet);
        switch (opcode)
        {
            case SayRequest:
                if (TryLine(packet, out var said))
                    Say(session, said, repository);
                else
                    Unanswered(session, opcode, packet.Length, "is not [seq][text NUL]");
                return true;
            case ShoutRequest:
                if (TryLine(packet, out var shouted))
                    result = Shout(session, BinaryPrimitives.ReadInt32BigEndian(packet[2..]), shouted, repository);
                else
                    Unanswered(session, opcode, packet.Length, "is not [seq][text NUL]");
                return true;
            case TellRequest:
                if (TryTell(packet, out var name, out var text))
                {
                    // testing.chatRates: a tell over the connection's rate is dropped unanswered (ChatRateLimiter); off: nothing.
                    if (ChatRateLimiter.Active && ChatRateLimiter.Dropped(session.ConnectionId, ChatRateLimiter.ChatKind.Tell)) return true;
                    result = Tell(session, name, text, repository, OriginOf(packet, name.Length));
                }
                else
                    Unanswered(session, opcode, packet.Length, "is not [seq][name NUL][u16 origin][text NUL]");
                return true;
            default:
                return false;
        }
    }

    private static void Say(GameSessionContext session, ReadOnlySpan<byte> text, IGameRepository repository)
    {
        if (text.IsEmpty)
            return;
        // testing.chatRates: a say over the connection's rate is heard by no one (ChatRateLimiter); off: nothing.
        if (ChatRateLimiter.Active && ChatRateLimiter.Dropped(session.ConnectionId, ChatRateLimiter.ChatKind.Say)) return;
        var copy = text.ToArray();
        // testing.communicationSettings retail: Contact of each listener decides, with the block list when it is on.
        if (CommunicationSettings.On) ScenePresence.RelayAmong(session.ConnectionId, CommunicationSettings.Hears(session.CharacterId, Friends.Blocks ? (_, listener) => !FriendsChat.Blocked(repository, new FriendKey(session.AccountId, session.CharacterId), new FriendKey(listener.AccountId, listener.CharacterId), session.ConnectionId) : null), speaker => Heard(SayHeard, session, speaker, copy, repository), "chat"); else
        // testing.friends retail: a listener with a block either way with the speaker does not hear the line.
        if (Friends.Blocks) FriendsChat.Relay(session, speaker => Heard(SayHeard, session, speaker, copy, repository), "chat", repository); else
        ScenePresence.Relay(session.ConnectionId, speaker => Heard(SayHeard, session, speaker, copy, repository), "chat");
    }

    private static GameProtocolResult Shout(GameSessionContext session, int sequence, ReadOnlySpan<byte> text,
        IGameRepository repository)
    {
        if (text.IsEmpty)
            return GameProtocolResult.None;
        // testing.chatRates: a shout of no Generic scene has no place of the town's and takes the connection's token here
        // (ChatRateLimiter); off: nothing.
        if (ChatRateLimiter.Active && ScenePresence.SceneKeyOf(session.ConnectionId) == 0 && ChatRateLimiter.Dropped(session.ConnectionId, ChatRateLimiter.ChatKind.Shout)) return GameProtocolResult.None;
        var copy = text.ToArray();
        // testing.friends retail: a listener with a block either way with the speaker does not hear the shout.
        var key = new FriendKey(session.AccountId, session.CharacterId);
        Func<ScenePresence.ChatPeer, ScenePresence.ChatPeer, bool>? hears = Friends.Blocks
            ? (_, listener) => !FriendsChat.Blocked(repository, key, new FriendKey(listener.AccountId, listener.CharacterId), session.ConnectionId)
            : null;
        // testing.communicationSettings retail: Contact of each listener decides as well, without a storage read or a lock per listener.
        if (CommunicationSettings.On) hears = CommunicationSettings.Hears(session.CharacterId, hears);
        var reach = ScenePresence.RelayTown(session.ConnectionId, Clock, hears, speaker => Shouted(session, speaker, copy, repository), "shout");
        // testing.chatRates: a shout past the town's bounds and past the rates went to no one and has no own 0504 (ChatRateLimiter); off:
        // never.
        if (reach.Dropped) return GameProtocolResult.None;
        if (reach.Held)
        {
            var line = Lines.Admit($"Game[{session.ConnectionId}] shout: past the town's bounds ({ScenePresence.TownShoutsAtOnce} at once " +
                $"and one more every {ScenePresence.TownShoutMilliseconds} ms for a connection, {ScenePresence.TownShoutsPerSecond} a second " +
                "for the town), its own scene only");
            if (line is not null)
                ConsoleLog.Info(line);
        }
        return GameProtocolResult.One(BuildOwnShout(sequence, copy));
    }

    /// <summary>
    /// The 6A04 of a shout for the speaker's scene (its peer id) and for the other Generic scenes (id 0, <see cref="BuildFarShout"/>), or
    /// nothing when the speaker's character cannot be read.
    /// </summary>
    private static (IReadOnlyList<byte[]> Near, IReadOnlyList<byte[]> Far) Shouted(GameSessionContext session,
        ScenePresence.ChatPeer speaker, byte[] text, IGameRepository repository)
    {
        var character = PeerRecords.Reader(repository).GetCharacter(session.AccountId, session.CharacterId);
        if (character is null)
        {
            Unread(session, ShoutRequest);
            return ([], []);
        }
        Remember(session.AccountId, session.CharacterId, character);
        var (name, origin) = LineOf(character);
        return ([BuildHeard(ShoutHeard, speaker.EntityId, name, origin, text)], [BuildFarShout(name, origin, text)]);
    }
    /// <summary>Plazas, taverns, markets, courtyards and offices of all three cities, plus the Peach Garden plazas.</summary>
    internal static bool IsPublicTown(int key) =>
        (((key & ~0xFF) is 0x00030100 or 0x00030200 or 0x00030300) && (key & 0xFF) is >= 2 and <= 10) ||
        ((key & ~0xFF) == 0x00031E00 && (key & 0xFF) is >= 2 and <= 4);


    /// <summary>The 6A01 or 6A04 of one line for the others, or nothing when the speaker's character cannot be read.</summary>
    private static IReadOnlyList<byte[]> Heard(ushort opcode, GameSessionContext session, ScenePresence.ChatPeer speaker,
        byte[] text, IGameRepository repository)
    {
        var character = PeerRecords.Reader(repository).GetCharacter(session.AccountId, session.CharacterId);
        if (character is null)
        {
            Unread(session, opcode == SayHeard ? SayRequest : ShoutRequest);
            return [];
        }
        Remember(session.AccountId, session.CharacterId, character);
        var (name, origin) = LineOf(character);
        return [BuildHeard(opcode, speaker.EntityId, name, origin, text)];
    }

    private static GameProtocolResult Tell(GameSessionContext session, ReadOnlySpan<byte> name, ReadOnlySpan<byte> text,
        IGameRepository repository, ushort wanted, ScenePresence.ChatPeer? known = null)
    {
        if (text.IsEmpty)
            return GameProtocolResult.None;
        var reader = PeerRecords.Reader(repository);
        var roster = ScenePresence.ChatRoster(session.ConnectionId, out var own);
        // testing.battleTell: the characters away in a battle are looked up with the open connections; off: nothing.
        if (BattleTell.On) BattleTell.AddAway(roster);
        // testing.sameName retail: the origin of the request, or the suffix of the name, tells characters of one name apart.
        var decided = true;
        // testing.battleTell live: a line out of a battle names a character its lookup has found (TownChat.Battle.cs).
        var found = known is not null ? known : Login.SameName.Retail ? FindAt(roster, own, name, wanted, reader, out decided) : Find(roster, own, name, reader, out decided);
        // testing.characterNames client10: nobody has the name itself; the one whose longer stored name the client shows as this one.
        if (Login.CharacterNames.On && found is null && decided) found = FindShown(roster, name, wanted, reader);
        // testing.battleTell live: "/r" after a battle names the own character and means the last one outside (TownChat.Battle.cs); off:
        // nothing.
        if (BattleTell.Live && known is null && MeansLastOutside(session, name, wanted, roster, reader, ref found)) decided = true;
        if (!decided)
        {
            var open = Lines.Admit($"Game[{session.ConnectionId}] tell to \"{Printable(name)}\": the {Names.Count} names held and " +
                $"{TellReads} character reads did not decide it; 6A08 kind 2 (0x700FA \"The specified character cannot respond.\")");
            if (open is not null)
                ConsoleLog.Info(open);
            return GameProtocolResult.One(BuildTell(0, TellUnable, [], []));
        }
        if (found is { } target)
        {
            var teller = reader.GetCharacter(session.AccountId, session.CharacterId);
            if (teller is null)
            {
                Unread(session, TellRequest);
                return GameProtocolResult.None;
            }
            Remember(session.AccountId, session.CharacterId, teller);
            var entity = own is { SceneKey: not 0 } mine && target.SceneKey == mine.SceneKey && target.ConnectionId != session.ConnectionId
                ? mine.EntityId
                : 0;
            var (label, origin) = LineOf(teller);
            var line = BuildTell(entity, TellLine, label, origin, text);
            // testing.friends retail: a block either way gives the teller 6A08 kind 2 (0x700FA) and the target nothing.
            if (Friends.Blocks && FriendsChat.TellBlocked(session, target, repository)) return GameProtocolResult.One(BuildTell(0, TellUnable, [], [])); else
            // testing.communicationSettings retail: a teller the target's Contact does not take gets 6A08 kind 2 and the target nothing,
            // also while it is away in a battle.
            if (CommunicationSettings.On && CommunicationSettings.TellRefused(session, target)) return GameProtocolResult.One(BuildTell(0, TellUnable, [], [])); else
            // testing.battleTell: a character away in a battle is answered 6A08 kind 2 or its line is kept (BattleTell); off: nothing.
            if (BattleTell.On && BattleTell.TryKeep(session, target, label, origin, text, out var kept)) return kept; else
            if (ScenePresence.TryPush(target.ConnectionId, [line], $"tell to Game[{target.ConnectionId}]"))
                // testing.communicationSettings retail: the tell arrived; a target that set itself Away answers it with 6A08 kind 2.
                if (CommunicationSettings.On) return CommunicationSettings.TellAnswer(session, target.CharacterId); else
                return GameProtocolResult.None;
            // The connection ended between the lookup and the push: a character that left for a battle meanwhile is away.
            if (BattleTell.On && BattleTell.TryKeep(session, target, label, origin, text, out var late)) return late;
        }
        var refused = Lines.Admit($"Game[{session.ConnectionId}] tell to \"{Printable(name)}\": no open connection holds that " +
            "character; 6A08 kind 1 (0x700F9 \"Unable to find the specified character.\")");
        if (refused is not null)
            ConsoleLog.Info(refused);
        return GameProtocolResult.One(BuildTell(0, TellUnknown, [], []));
    }

    private static ScenePresence.ChatPeer? Find(List<ScenePresence.ChatPeer> roster, ScenePresence.ChatPeer? own,
        ReadOnlySpan<byte> wanted, IGameRepository reader, out bool decided)
    {
        decided = true;
        ScenePresence.ChatPeer? best = null;
        var bestLength = -1;
        List<ScenePresence.ChatPeer>? unread = null;
        foreach (var peer in roster)
        {
            if (!Names.TryGetValue((peer.AccountId, peer.CharacterId), out var known))
            {
                (unread ??= []).Add(peer);
                continue;
            }
            var name = known.Name;
            if (name.Length <= bestLength || !NameMatches(wanted, name))
                continue;
            best = peer;
            bestLength = name.Length;
            if (name.Length == wanted.Length)
                return best;
        }
        if (unread is null)
            return best;
        var scene = own is { SceneKey: not 0 } mine ? mine.SceneKey : 0;
        var reads = 0;
        foreach (var near in new[] { true, false })
        {
            foreach (var peer in unread)
            {
                if ((scene != 0 && peer.SceneKey == scene) != near)
                    continue;
                if (reads == TellReads)
                {
                    decided = false;
                    return best;
                }
                reads++;
                var character = reader.GetCharacter(peer.AccountId, peer.CharacterId);
                if (character is null)
                    continue;
                var name = Remember(peer.AccountId, peer.CharacterId, character);
                if (name.Length <= bestLength || !NameMatches(wanted, name))
                    continue;
                best = peer;
                bestLength = name.Length;
                if (name.Length == wanted.Length)
                    return best;
            }
        }
        return best;
    }

    public static bool NameMatches(ReadOnlySpan<byte> wanted, ReadOnlySpan<byte> name)
    {
        if (name.IsEmpty || wanted.Length < name.Length || wanted.Length > name.Length && wanted[name.Length] != (byte)'.')
            return false;
        for (var index = 0; index < name.Length; index++)
            if (Fold(wanted[index]) != Fold(name[index]))
                return false;
        return true;
    }

    private static byte Fold(byte value) => value is >= (byte)'a' and <= (byte)'z' ? (byte)(value - 32) : value;

    private static byte[] Remember(int accountId, int characterId, Character character)
    {
        if (Names.TryGetValue((accountId, characterId), out var known))
            return known.Name;
        if (Names.Count >= RememberedNames)
            Prune();
        var remembered = KnownOf(character);
        Names[(accountId, characterId)] = remembered;
        return remembered.Name;
    }

    /// <summary>
    /// Drops the names of characters no open connection holds (a tell looks only among those), and empties the map when the open
    /// connections alone fill it.
    /// </summary>
    private static void Prune()
    {
        var open = ScenePresence.ChatRoster(0, out _).Select(peer => (peer.AccountId, peer.CharacterId)).ToHashSet();
        foreach (var key in Names.Keys)
            if (!open.Contains(key))
                Names.TryRemove(key, out _);
        if (Names.Count >= RememberedNames)
            Names.Clear();
    }

    public static (byte[] Name, ushort Origin) LineOf(Character character)
    {
        ArgumentNullException.ThrowIfNull(character);
        if ((int)character.Origin is < FirstOrigin or > LastOrigin)
            return (Login.CharacterNames.On ? ShortLabelOf(character) : LabelOf(character), 0);
        var name = Encoding.UTF8.GetBytes(Login.CharacterNames.Wire(character.Name));
        return (name.Length <= NameBytes ? name : name[..NameBytes], (ushort)character.Origin);
    }

    /// <summary>
    /// The name 03:0F puts over the character's head for another player: the same UTF-8 bytes, cut at <see cref="NameBytes"/> as there.
    /// </summary>
    public static byte[] LabelOf(Character character)
    {
        ArgumentNullException.ThrowIfNull(character);
        var name = Encoding.UTF8.GetBytes(OriginSuffix.Active
            ? OriginSuffix.Qualified(character)
            : $"{Login.CharacterNames.Wire(character.Name)}.DH{Math.Max(1, (int)character.ServerId)}");
        return name.Length <= NameBytes ? name : name[..NameBytes];
    }

    public static byte[] BuildHeard(ushort opcode, int entityId, ReadOnlySpan<byte> name, ReadOnlySpan<byte> text) =>
        BuildHeard(opcode, entityId, name, 0, text);

    public static byte[] BuildHeard(ushort opcode, int entityId, ReadOnlySpan<byte> name, ushort origin, ReadOnlySpan<byte> text)
    {
        if (opcode is not (SayHeard or ShoutHeard))
            throw new ArgumentOutOfRangeException(nameof(opcode));
        if (!(opcode == ShoutHeard && entityId == 0) &&
            (entityId is < ScenePresence.FirstEntityId or > ScenePresence.LastEntityId))
            throw new ArgumentOutOfRangeException(nameof(entityId), "the speaker's body is a peer id of the scene (or 0 for a remote shout)");
        if (origin > LastOrigin)
            throw new ArgumentOutOfRangeException(nameof(origin), "a line's origin is 0 or one the creation screen offers");
        return Build(opcode, entityId, 0, name, origin, text);
    }

    /// <summary>6A04 for a listener outside the speaker's scene.</summary>
    public static byte[] BuildFarShout(ReadOnlySpan<byte> name, ushort origin, ReadOnlySpan<byte> text)
    {
        if (origin > LastOrigin)
            throw new ArgumentOutOfRangeException(nameof(origin), "a line's origin is 0 or one the creation screen offers");
        return Build(ShoutHeard, 0, 0, name, origin, text);
    }

    /// <summary>
    /// 6A08: a line of kind 0 from <paramref name="entityId"/> (a peer id, or 0 for no body), or kind 1/2 with id 0; origin 0.
    /// </summary>
    public static byte[] BuildTell(int entityId, ushort kind, ReadOnlySpan<byte> name, ReadOnlySpan<byte> text) =>
        BuildTell(entityId, kind, name, 0, text);

    /// <summary>6A08 (a line 6A06 under testing.tellSound retail).</summary>
    public static byte[] BuildTell(int entityId, ushort kind, ReadOnlySpan<byte> name, ushort origin, ReadOnlySpan<byte> text)
    {
        if (kind > TellUnable)
            throw new ArgumentOutOfRangeException(nameof(kind));
        if (entityId != 0 && (kind != TellLine || entityId is < ScenePresence.FirstEntityId or > ScenePresence.LastEntityId))
            throw new ArgumentOutOfRangeException(nameof(entityId), "a tell names a peer id of the scene or 0");
        if (origin > LastOrigin || origin != 0 && kind != TellLine)
            throw new ArgumentOutOfRangeException(nameof(origin), "a tell line's origin is 0 or one the creation screen offers");
        // testing.tellSound retail: a line, kind 0, is 6A06, the same packet with a sound (TellSound); off: 6A08.
        return Build(TellSound.Opcode(kind), entityId, kind, name, origin, text);
    }

    /// <summary>0504 for the speaker's own shout: the layout of <see cref="GameWireCodec.BuildChatDisplay"/>, the text as sent.</summary>
    public static byte[] BuildOwnShout(int sequence, ReadOnlySpan<byte> text)
    {
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(OwnShout);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        writer.WriteByte(0);
        writer.WriteBytes(Field(text, TextBytes));
        writer.WriteByte(0);
        return writer.ToArray();
    }

    private static byte[] Build(ushort opcode, int entityId, ushort second, ReadOnlySpan<byte> name, ushort origin, ReadOnlySpan<byte> text)
    {
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(opcode);
        writer.WriteInt32(entityId);
        writer.WriteUInt16(second);
        writer.WriteBytes(Field(name, NameBytes));
        writer.WriteByte(0);
        writer.WriteUInt16(origin);
        writer.WriteBytes(Field(text, TextBytes));
        writer.WriteByte(0);
        return writer.ToArray();
    }

    /// <summary>The bytes up to the first NUL, at most <paramref name="limit"/>.</summary>
    private static ReadOnlySpan<byte> Field(ReadOnlySpan<byte> value, int limit)
    {
        var end = value.IndexOf((byte)0);
        if (end >= 0)
            value = value[..end];
        return value.Length <= limit ? value : value[..limit];
    }

    /// <summary>[op][seq][text][NUL] with no other NUL: the text.</summary>
    private static bool TryLine(ReadOnlySpan<byte> packet, out ReadOnlySpan<byte> text)
    {
        text = default;
        if (packet.Length < 7 || packet[^1] != 0)
            return false;
        var body = packet[6..^1];
        if (body.IndexOf((byte)0) >= 0)
            return false;
        text = body;
        return true;
    }

    /// <summary>[op][seq][name NUL][u16 origin][text NUL], a name of one byte or more and nothing after the text's NUL.</summary>
    private static bool TryTell(ReadOnlySpan<byte> packet, out ReadOnlySpan<byte> name, out ReadOnlySpan<byte> text)
    {
        name = text = default;
        if (packet.Length < 6)
            return false;
        var body = packet[6..];
        var end = body.IndexOf((byte)0);
        if (end <= 0)
            return false;
        var rest = body[(end + 1)..];
        if (rest.Length < 3 || rest[^1] != 0)
            return false;
        var line = rest[2..^1];
        if (line.IndexOf((byte)0) >= 0)
            return false;
        name = body[..end];
        text = line;
        return true;
    }

    private static void Unanswered(GameSessionContext session, ushort opcode, int length, string why)
    {
        var line = Lines.Admit($"Game[{session.ConnectionId}] town chat 0x{opcode:X4} ({length} B) {why}; unanswered.");
        if (line is not null)
            ConsoleLog.Warning(line);
    }

    private static void Unread(GameSessionContext session, ushort opcode)
    {
        var line = Lines.Admit($"Game[{session.ConnectionId}] town chat 0x{opcode:X4}: the speaker's character is not read; unanswered.");
        if (line is not null)
            ConsoleLog.Warning(line);
    }

    private static string Printable(ReadOnlySpan<byte> name)
    {
        var text = new StringBuilder(Math.Min(name.Length, NameBytes + 6));
        foreach (var value in name[..Math.Min(name.Length, NameBytes + 6)])
            text.Append(value is >= 0x20 and < 0x7F && value != (byte)'"' ? (char)value : '?');
        return text.ToString();
    }

    /// <summary>The tell and reply of Battle Preparations: the lookup and the answers of 0506.</summary>
    internal static GameProtocolResult RoomTell(GameSessionContext session, ReadOnlySpan<byte> name, ReadOnlySpan<byte> text,
        IGameRepository repository, ushort origin)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(repository);
        return Tell(session, name, text, repository, origin);
    }

    internal static bool IsTownShoutPush(IReadOnlyList<byte[]> packets) =>
        packets.Count == 1 && packets[0].Length >= 2 &&
        BinaryPrimitives.ReadUInt16BigEndian(packets[0]) == ShoutHeard;
}
