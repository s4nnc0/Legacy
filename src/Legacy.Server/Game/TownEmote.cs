using System.Buffers.Binary;
using System.Collections.Frozen;
using System.Runtime.CompilerServices;
using System.Text;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Persistence;
using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

/// <summary><see cref="EmotesTestingRule"/>: the emotes of a town (/bow, /wave, /sit and the others).</summary>
public static partial class TownEmote
{
    /// <summary>The emote of the town's chat box and the action of the own body.</summary>
    public const ushort EmoteRequest = 0x0502, ActionRequest = 0x030E;

    /// <summary>The emote line and another body's action.</summary>
    public const ushort EmoteHeard = 0x6A02, ActionHeard = 0x681A;

    /// <summary>The lengths of 0502: two empty texts, and the builder's bound.</summary>
    public const int ShortestRequest = 2 + 4 + 1 + 1 + 2 + 2, LongestRequest = 0x45A;

    /// <summary>030E: opcode, sequence, action.</summary>
    public const int ActionRequestLength = 7;

    public const int TextBytes = 0x21C;

    public const int NameBytes = 30;

    public const ushort FreeText = 0x0D;

    /// <summary>/trick: its action follows the lieutenant beside the speaker; under all, <see cref="TrickServed"/>.</summary>
    public const ushort Trick = 0x39;

    /// <summary>
    /// Emote lines of one connection: three at once and one more every 3 s, the client's own wait between two emotes; /emote skips that
    /// wait, so only this bounds it.
    /// </summary>
    public const int LinesAtOnce = 3, LineMilliseconds = 3000;

    /// <summary>Actions of one connection: six at once and one more every second.</summary>
    public const int ActionsAtOnce = 6, ActionMilliseconds = 1000;

    /// <summary>The span of one "Emotes" line.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(60);

    /// <summary>One emote of the client.</summary>
    internal readonly record struct Emote(ushort Id, byte Action, bool Special);

    /// <summary>The client's emotes with an action.</summary>
    internal static readonly Emote[] Table =
    [
        new(0x0E, 0x03, false),
        new(0x0F, 0x00, false),
        new(0x10, 0x32, false),
        new(0x11, 0x33, false),
        new(0x12, 0x34, false),
        new(0x13, 0x36, false),
        new(0x14, 0x37, false),
        new(0x15, 0x38, false),
        new(0x16, 0x39, false),
        new(0x17, 0x3A, false),
        new(0x18, 0x3B, false),
        new(0x19, 0x3C, false),
        new(0x1A, 0x3D, false),
        new(0x1B, 0x3E, false),
        new(0x1C, 0x3F, false),
        new(0x1D, 0x40, false),
        new(0x1E, 0x41, false),
        new(0x1F, 0x42, false),
        new(0x20, 0x44, false),
        new(0x21, 0x05, false),
        new(0x22, 0x45, false),
        new(0x23, 0x35, false),
        new(0x24, 0x47, false),
        new(0x25, 0x48, false),
        new(0x26, 0x49, false),
        new(0x27, 0x4B, false),
        new(0x28, 0x4E, false),
        new(0x29, 0x4D, false),
        new(0x2A, 0x7F, true),
        new(0x2B, 0x88, true),
        new(0x2C, 0x25, true),
        new(0x2D, 0x07, false),
        new(0x2E, 0x89, true),
        new(0x2F, 0x8A, true),
        new(0x30, 0x8B, true),
        new(0x31, 0x8C, true),
        new(0x32, 0x8D, true),
        new(0x33, 0x8E, true),
        new(0x34, 0x27, true),
        new(0x35, 0x8F, true),
        new(0x36, 0x90, true),
        new(0x37, 0x2C, true),
        new(0x38, 0x98, true),
        new(0x3A, 0x9B, true),
        new(0x3B, 0x96, true),
        new(0x3C, 0x95, true),
        new(0x3D, 0x29, true),
        new(0x3E, 0xAA, true),
        new(0x3F, 0xAB, true),
        new(0x40, 0xAF, true),
    ];

    /// <summary>
    /// The actions 030E carries beside those of the table: seated on a chair, 4, the starlight's seat, 0x26, and on a bench, 0x31.
    /// </summary>
    internal static readonly byte[] SeatActions = [0x04, 0x26, 0x31];

    /// <summary>
    /// The actions of the own body beside its animal in /trick: class 4 0x9D, class 7 0x2F; class 8 plays 0x3E, the one of guts.
    /// </summary>
    internal static readonly byte[] TrickActions = [0x9D, 0x2F];

    private static readonly FrozenSet<ushort> NaturalIds = Ids(special: false), AllIds = Ids(special: true);
    private static readonly FrozenSet<byte> NaturalActions = Actions(special: false), AllActions = Actions(special: true);

    /// <summary>The lines of requests that are not served: ten per ten seconds, the rest counted.</summary>
    internal static readonly FaultLineBudget Lines = new(10, TimeSpan.FromSeconds(10));

    private static readonly ConditionalWeakTable<GameSessionContext, Allowances> Allowed = new();
    private static readonly object TimerGate = new();
    private static volatile EmotesTestingRule _rule = EmotesTestingRule.Off;
    private static ITimer? _summaryTimer;
    private static int _exitHooked;
    private static long _emotes, _actions, _refused, _over, _summaryFailures;

    /// <summary>The clock of the two allowances in milliseconds.</summary>
    internal static Func<long> Clock { get; set; } = static () => Environment.TickCount64;

    internal static TimeProvider Timers { get; set; } = TimeProvider.System;

    /// <summary>The rule of every request afterwards (testing.emotes, set once at start in both roles).</summary>
    public static EmotesTestingRule Rule => _rule;

    /// <summary>The test of the hook: false under off.</summary>
    public static bool On => _rule != EmotesTestingRule.Off;

    /// <summary>Sets the rule; a value outside the enum is refused and the rule stays.</summary>
    public static void Use(EmotesTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.emotes must be off, retail or all; the configuration gives {rule:D}.");
        var on = rule != EmotesTestingRule.Off;
        lock (TimerGate)
        {
            _rule = rule;
            if (on)
                _summaryTimer ??= Timers.CreateTimer(static _ => SummaryFromTimer(), null, Window, Window);
            else if (_summaryTimer is { } timer)
            {
                _summaryTimer = null;
                timer.Dispose();
            }
        }
        // The last window's counts at a stop of the process (registered once).
        if (on && Interlocked.Exchange(ref _exitHooked, 1) == 0)
            ExitSummaries.Register("emotes/min", Flush);
        if (!on)
            Flush();
    }

    /// <summary>The start line of testing.emotes.</summary>
    public static string StartLine() => _rule == EmotesTestingRule.Off
        ? "Emotes: Off (0502 and 030E reach no handler and are swallowed)."
        : $"Emotes: {_rule} (0502 of a character in a town: 6A02 back for its own body 0x100 with result 0, and to every other " +
          "body of its Generic scene with its peer id, the bare name, prefix 0, the target and the text cut at 0x21C; emotes " +
          (_rule == EmotesTestingRule.All ? "0x0E..0x40, 0x39 (trick) only with an animal lieutenant beside the speaker," : "0x0E..0x29 and 0x2D, not the special ones") +
          " and 0x0D with a text; 0x0E, 0x2C and 0x2D that are not served: 6A02 with result -1 to the speaker alone; " +
          $"030E: 681A with its peer id to the same bodies for {ActionsOf(_rule).Count} actions, those of " +
          "the emotes and the seats 4, 0x26 and 0x31; 0577 of a member of a room: 6A77 back and to the others of its team; in the House the echo alone; a blocked player does not hear the line and " +
          $"sees the action; at most {LinesAtOnce} emotes at once and one more every {LineMilliseconds} ms, {ActionsAtOnce} " +
          $"actions at once and one more every {ActionMilliseconds} ms for a connection; one \"Emotes\" line every " +
          $"{Window.TotalSeconds:0} s with emotes).";

    /// <summary>The emotes with an action served under <paramref name="rule"/>.</summary>
    internal static FrozenSet<ushort> IdsOf(EmotesTestingRule rule) => rule == EmotesTestingRule.All ? AllIds : NaturalIds;

    /// <summary>The actions relayed under <paramref name="rule"/>.</summary>
    internal static FrozenSet<byte> ActionsOf(EmotesTestingRule rule) => rule == EmotesTestingRule.All ? AllActions : NaturalActions;

    /// <summary>0502 and 030E of a logged-in Game connection, ahead of the town's chat (<see cref="NpcServiceProtocol"/>).</summary>
    public static bool TryProcess(GameSessionContext session, ReadOnlySpan<byte> packet, IGameRepository repository, out GameProtocolResult result)
    {
        ArgumentNullException.ThrowIfNull(session);
        result = GameProtocolResult.None;
        SocialPresence.HookProbe?.Invoke("TownEmote.TryProcess", session.ConnectionId);
        var rule = _rule;
        if (rule == EmotesTestingRule.Off || packet.Length < 2)
            return false;
        var opcode = BinaryPrimitives.ReadUInt16BigEndian(packet);
        if (opcode is not (EmoteRequest or ActionRequest or RoomEmoteRequest))
            return false;
        ArgumentNullException.ThrowIfNull(repository);
        if (opcode == RoomEmoteRequest)
            return SayInRoom(session, packet, rule, repository, ref result);
        if (!ScenePresence.Enabled || session.AccountId <= 0 || session.CharacterId <= 0)
            return false;
        if (opcode == EmoteRequest)
            Say(session, packet, rule, repository, ref result);
        else
            Act(session, packet, rule);
        return true;
    }

    private static void Say(GameSessionContext session, ReadOnlySpan<byte> packet, EmotesTestingRule rule, IGameRepository repository,
        ref GameProtocolResult result)
    {
        if (!TryEmote(packet, out var emote, out var target, out var text))
        {
            Refused(session, EmoteRequest, $"({packet.Length} B) is not [seq][target NUL][text NUL][u16 emote][u16 origin] of at " +
                $"most 0x{LongestRequest:X} bytes");
            return;
        }
        target = Whole(target, TextBytes);
        text = Whole(text, TextBytes);
        if (emote == FreeText ? text.IsEmpty : emote == Trick ? !TrickServed(session, rule, target) : !IdsOf(rule).Contains(emote))
        {
            Refused(session, EmoteRequest, $"emote 0x{emote:X2} is not served ({rule})");
            result = NotServed(emote);
            return;
        }
        if (!Allowed.GetValue(session, static _ => new Allowances()).Emotes.Admit(Clock()))
        {
            Interlocked.Increment(ref _over);
            result = NotServed(emote);
            return;
        }
        var character = PeerRecords.Reader(repository).GetCharacter(session.AccountId, session.CharacterId);
        if (character is null)
        {
            Refused(session, EmoteRequest, "of a character that is not read");
            result = NotServed(emote);
            return;
        }
        var name = Encoding.UTF8.GetBytes(Login.CharacterNames.Wire(character.Name));
        var line = BuildHeard(GameWireCodec.PlayerEntityId, emote, name, target, text);
        // testing.communicationSettings retail: Contact of each listener decides, with the block list when it is on, as a say.
        if (CommunicationSettings.On)
            ScenePresence.RelayQuiet(session.ConnectionId, CommunicationSettings.Hears(session.CharacterId, Friends.Blocks
                ? (speaker, listener) => !FriendsChat.Blocked(repository, new FriendKey(speaker.AccountId, speaker.CharacterId),
                    new FriendKey(listener.AccountId, listener.CharacterId), speaker.ConnectionId)
                : null), speaker => ForPeer(line, speaker.EntityId)); else
        // testing.friends with testing.friendBlocks: a player with a block either way does not hear the line, as a say.
        ScenePresence.RelayQuiet(session.ConnectionId,
            Friends.Blocks
                ? (speaker, listener) => !FriendsChat.Blocked(repository, new FriendKey(speaker.AccountId, speaker.CharacterId),
                    new FriendKey(listener.AccountId, listener.CharacterId), speaker.ConnectionId)
                : null,
            speaker => ForPeer(line, speaker.EntityId));
        Interlocked.Increment(ref _emotes);
        result = GameProtocolResult.One(line);
    }

    private static void Act(GameSessionContext session, ReadOnlySpan<byte> packet, EmotesTestingRule rule)
    {
        if (packet.Length != ActionRequestLength)
        {
            Refused(session, ActionRequest, $"({packet.Length} B) is not [seq][u8 action]");
            return;
        }
        var action = packet[6];
        if (!ActionsOf(rule).Contains(action))
        {
            Refused(session, ActionRequest, $"action 0x{action:X2} is no emote's ({rule}); not relayed");
            return;
        }
        if (!Allowed.GetValue(session, static _ => new Allowances()).Actions.Admit(Clock()))
        {
            Interlocked.Increment(ref _over);
            return;
        }
        // Not filtered by blocks: the others see the body walk, sit and stand.
        if (ScenePresence.RelayQuiet(session.ConnectionId, null, speaker => BuildAction(speaker.EntityId, action)) > 0)
            Interlocked.Increment(ref _actions);
    }

    /// <summary>0502: [op][seq][target NUL][text NUL][u16 emote][u16 origin] of <see cref="ShortestRequest"/>..</summary>
    internal static bool TryEmote(ReadOnlySpan<byte> packet, out ushort emote, out ReadOnlySpan<byte> target, out ReadOnlySpan<byte> text)
    {
        emote = 0;
        target = text = default;
        if (packet.Length is < ShortestRequest or > LongestRequest)
            return false;
        var body = packet[6..];
        var first = body.IndexOf((byte)0);
        if (first is < 0 or > TextBytes)
            return false;
        var rest = body[(first + 1)..];
        var second = rest.IndexOf((byte)0);
        if (second is < 0 or > TextBytes || rest.Length != second + 1 + 4)
            return false;
        emote = BinaryPrimitives.ReadUInt16BigEndian(rest[(second + 1)..]);
        target = body[..first];
        text = rest[..second];
        return true;
    }

    internal static byte[] BuildHeard(int entityId, ushort emote, ReadOnlySpan<byte> name, ReadOnlySpan<byte> target, ReadOnlySpan<byte> text)
    {
        if (entityId != GameWireCodec.PlayerEntityId && entityId is < ScenePresence.FirstEntityId or > ScenePresence.LastEntityId)
            throw new ArgumentOutOfRangeException(nameof(entityId));
        if (emote is not (FreeText or Trick) && !AllIds.Contains(emote))
            throw new ArgumentOutOfRangeException(nameof(emote));
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(EmoteHeard);
        writer.WriteInt32(entityId);
        writer.WriteUInt16(emote);
        writer.WriteUInt16(0);
        writer.WriteBytes(Whole(name, NameBytes));
        writer.WriteByte(0);
        writer.WriteUInt16(0);
        writer.WriteByte(0);
        writer.WriteBytes(Whole(target, TextBytes));
        writer.WriteByte(0);
        writer.WriteBytes(Whole(text, TextBytes));
        writer.WriteByte(0);
        return writer.ToArray();
    }

    /// <summary>Whether the client waits for the answer of an emote.</summary>
    private static bool TakesSeat(ushort emote) => emote is 0x0E or 0x2C or 0x2D;

    /// <summary>What the speaker alone gets for a whole 0502 that is not served: <see cref="BuildRefused"/> or nothing.</summary>
    private static GameProtocolResult NotServed(ushort emote) =>
        TakesSeat(emote) ? GameProtocolResult.One(BuildRefused(emote)) : GameProtocolResult.None;

    /// <summary>6A02 with the result -1 for the own body.</summary>
    internal static byte[] BuildRefused(ushort emote)
    {
        if (!TakesSeat(emote))
            throw new ArgumentOutOfRangeException(nameof(emote));
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(EmoteHeard);
        writer.WriteInt32(GameWireCodec.PlayerEntityId);
        writer.WriteUInt16(emote);
        writer.WriteUInt16(0xFFFF);
        writer.WriteBytes([(byte)'-', 0, 0, 0, 0, 0, 0]);
        return writer.ToArray();
    }

    /// <summary>The same line for the others: the speaker's peer id in place of 0x100, never the listener's own id.</summary>
    private static byte[] ForPeer(byte[] line, int entityId)
    {
        if (entityId is < ScenePresence.FirstEntityId or > ScenePresence.LastEntityId)
            throw new ArgumentOutOfRangeException(nameof(entityId));
        var heard = (byte[])line.Clone();
        BinaryPrimitives.WriteInt32BigEndian(heard.AsSpan(2), entityId);
        return heard;
    }

    /// <summary>681A: a peer id and its action.</summary>
    internal static byte[] BuildAction(int entityId, byte action)
    {
        if (entityId is < ScenePresence.FirstEntityId or > ScenePresence.LastEntityId)
            throw new ArgumentOutOfRangeException(nameof(entityId));
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(ActionHeard);
        writer.WriteInt32(entityId);
        writer.WriteByte(action);
        return writer.ToArray();
    }

    internal static ReadOnlySpan<byte> Whole(ReadOnlySpan<byte> value, int limit)
    {
        var end = value.IndexOf((byte)0);
        if (end < 0)
            end = value.Length;
        end = Math.Min(end, limit);
        var at = 0;
        while (at < end)
        {
            var step = value[at] switch { >= 0xE0 => 3, >= 0xC0 => 2, _ => 1 };
            if (at + step > end)
                break;
            at += step;
        }
        return value[..at];
    }

    private static FrozenSet<ushort> Ids(bool special) =>
        Table.Where(emote => special || !emote.Special).Select(emote => emote.Id).ToFrozenSet();

    private static FrozenSet<byte> Actions(bool special) =>
        Table.Where(emote => special || !emote.Special).Select(emote => emote.Action).Concat(SeatActions).Concat(special ? TrickActions : []).ToFrozenSet();

    private static void Refused(GameSessionContext session, ushort opcode, string why)
    {
        Interlocked.Increment(ref _refused);
        if (Lines.Admit($"Game[{session.ConnectionId}] emote 0x{opcode:X4} {why}.") is { } line)
            ConsoleLog.Warning(line);
    }

    private static void SummaryFromTimer()
    {
        try
        {
            Flush();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Interlocked.Increment(ref _summaryFailures);
            LastChance.GuardedLine(error: false, $"Emotes summary not written: {exception.GetType().Name}: {exception.Message}");
        }
    }

    /// <summary>The counts since the last line as one line, when there is any; then a new window.</summary>
    internal static void Flush()
    {
        var emotes = Interlocked.Exchange(ref _emotes, 0);
        var actions = Interlocked.Exchange(ref _actions, 0);
        var refused = Interlocked.Exchange(ref _refused, 0);
        var over = Interlocked.Exchange(ref _over, 0);
        var failures = Interlocked.Exchange(ref _summaryFailures, 0);
        if ((emotes | actions | refused | over | failures) == 0)
            return;
        ConsoleLog.Info($"Emotes: {emotes} emotes, {actions} actions relayed, {refused} not served, {over} over the limit" +
            (failures > 0 ? $", {failures} summaries not written" : "") + " (emotes).");
    }

    /// <summary>The two allowances of one connection.</summary>
    private sealed class Allowances
    {
        public readonly Bucket Emotes = new(LinesAtOnce, LineMilliseconds);
        public readonly Bucket Actions = new(ActionsAtOnce, ActionMilliseconds);
    }

    private sealed class Bucket(int atOnce, int every)
    {
        private readonly object _gate = new();
        private long _saved = (long)atOnce * every;
        private long? _stamp;

        public bool Admit(long now)
        {
            lock (_gate)
            {
                _saved = Math.Min((long)atOnce * every, _saved + Math.Max(0, now - (_stamp ?? now)));
                _stamp = now;
                if (_saved < every)
                    return false;
                _saved -= every;
                return true;
            }
        }
    }
}
