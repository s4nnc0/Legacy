using System.Collections.Concurrent;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game;

/// <summary>The settings held in memory, one entry per character with an open Game connection, and Contact's decision over them.</summary>
public static partial class CommunicationSettings
{
    private sealed class Held(int accountId, int characterId, long connectionId)
    {
        public object Gate { get; } = new();
        public FriendKey Key { get; } = new(accountId, characterId);
        public long ConnectionId { get; } = connectionId;

        /// <summary>The settings; null until they are read.</summary>
        public volatile CommunicationValues? Values;

        /// <summary>The character's friends; null until they are read.</summary>
        public volatile IReadOnlySet<int>? Friends;

        /// <summary>Raised by every change of a friendship, so that a list read before it is read again.</summary>
        public int FriendsVersion;

        /// <summary>When its connection left for a battle; -1 while it is open.</summary>
        public long AwaySince = -1;

        public long WrittenAt = -1;
    }

    /// <summary>The reads of a friend list that changed under the reader before it is left unread (everything received).</summary>
    private const int FriendReads = 3;

    private static readonly ConcurrentDictionary<int, Held> Characters = new();
    private static readonly ConcurrentQueue<(Held Held, IGameRepository Repository)> Waiting = new();
    private static int _reading;

    internal static Action<Action> StartReader { get; set; } = static work => _ = Task.Run(work);

    /// <summary>Whether the character's settings are read and held.</summary>
    internal static bool Holds(int characterId) => HeldValues(characterId) is not null;

    /// <summary>Forgets every character.</summary>
    internal static void Reset()
    {
        Waiting.Clear();
        Characters.Clear();
    }

    private static CommunicationValues? HeldValues(int characterId) => Characters.TryGetValue(characterId, out var held) ? held.Values : null;

    /// <summary>The first packet of the character on this connection: a new entry, unless a newer connection of it has one.</summary>
    private static void Entered(GameSessionContext session, IGameRepository repository)
    {
        session.CommunicationCharacterId = session.CharacterId;
        var fresh = new Held(session.AccountId, session.CharacterId, session.ConnectionId);
        while (true)
        {
            if (!Characters.TryGetValue(session.CharacterId, out var old))
            {
                if (Characters.TryAdd(session.CharacterId, fresh))
                    break;
                continue;
            }
            if (old.ConnectionId > session.ConnectionId)
                return;
            if (Characters.TryUpdate(session.CharacterId, fresh, old))
                break;
        }
        Ask(fresh, repository);
    }

    public static void Closed(GameSessionContext session)
    {
        ArgumentNullException.ThrowIfNull(session);
        var now = Clock();
        if (Characters.TryGetValue(session.CharacterId, out var held) && held.ConnectionId == session.ConnectionId)
        {
            if (BattleTell.On && BattleTell.IsAway(session.CharacterId))
                Interlocked.Exchange(ref held.AwaySince, now);
            else
                Characters.TryRemove(KeyValuePair.Create(session.CharacterId, held));
        }
        foreach (var (character, kept) in Characters)
            if (Interlocked.Read(ref kept.AwaySince) is >= 0 and var since && now - since >= (long)BattleTell.LongestAway.TotalMilliseconds)
                Characters.TryRemove(KeyValuePair.Create(character, kept));
    }

    // ---- the one reader

    private static void Ask(Held held, IGameRepository repository)
    {
        Waiting.Enqueue((held, repository));
        if (Interlocked.CompareExchange(ref _reading, 1, 0) == 0)
            StartReader(ReadWaiting);
    }

    /// <summary>Reads the entries asked for, one after another; an entry whose connection ended meanwhile is not read.</summary>
    private static void ReadWaiting()
    {
        while (true)
        {
            while (Waiting.TryDequeue(out var next))
                if (Characters.TryGetValue(next.Held.Key.CharacterId, out var current) && ReferenceEquals(current, next.Held))
                    ReadOne(next.Held, next.Repository);
            // A full fence: the look at the queue below must not pass the write, or an entry queued in between waits for the next one.
            Interlocked.Exchange(ref _reading, 0);
            if (Waiting.IsEmpty || Interlocked.CompareExchange(ref _reading, 1, 0) != 0)
                return;
        }
    }

    private static void ReadOne(Held held, IGameRepository repository)
    {
        try
        {
            // The friends first: Contact Friend is decided as soon as the settings are there.
            ReadFriends(held, repository);
            if (held.Values is not null)
                return;
            var values = CommunicationSettingsStore.Of(repository, held.Key) ?? CommunicationValues.Default;
            // A 0323 stored meanwhile is the newer one.
            lock (held.Gate)
                held.Values ??= values;
        }
        catch (Exception exception)
        {
            // The reader's thread belongs to no connection: nothing may leave it.
            Fault($"communication: the settings of character {held.Key.CharacterId} are not read ({exception.GetType().Name}); everything is received.");
        }
    }

    private static void ReadFriends(Held held, IGameRepository repository)
    {
        for (var read = 0; read < FriendReads && held.Friends is null; read++)
        {
            var version = Volatile.Read(ref held.FriendsVersion);
            var friends = Game.Friends.On ? FriendStore.Of(repository, held.Key).Select(friend => friend.CharacterId).ToHashSet() : [];
            lock (held.Gate)
                if (held.FriendsVersion == version)
                    held.Friends = friends;
        }
    }

    /// <summary>The settings of a 0322 (kept only when none are held) or of a stored 0323.</summary>
    private static void Publish(int characterId, CommunicationValues values, bool replace, IGameRepository repository)
    {
        if (!Characters.TryGetValue(characterId, out var held))
            return;
        lock (held.Gate)
            if (replace || held.Values is null)
                held.Values = values;
        if (held.Friends is null)
            Ask(held, repository);
    }

    /// <summary>One write in <see cref="WriteMilliseconds"/> per character.</summary>
    private static bool AdmitWrite(int characterId)
    {
        if (!Characters.TryGetValue(characterId, out var held))
            return true;
        var now = Clock();
        lock (held.Gate)
        {
            if (held.WrittenAt >= 0 && now - held.WrittenAt < WriteMilliseconds)
                return false;
            held.WrittenAt = now;
            return true;
        }
    }

    /// <summary>A friendship of the two characters was made, or ended (deleted or blocked): both entries follow it.</summary>
    internal static void FriendsChanged(int characterA, int characterB, bool friends)
    {
        if (!On)
            return;
        Changed(characterA, characterB);
        Changed(characterB, characterA);
        void Changed(int character, int other)
        {
            if (!Characters.TryGetValue(character, out var held))
                return;
            lock (held.Gate)
            {
                held.FriendsVersion++;
                if (held.Friends is not { } old || old.Contains(other) == friends)
                    return;
                var next = old.ToHashSet();
                if (friends) next.Add(other); else next.Remove(other);
                held.Friends = next;
            }
        }
    }

    /// <summary>
    /// The characters that count as one Group with <paramref name="characterId"/> (Contact 1): its party, and under testing.guild retail
    /// the members of its guild.
    /// </summary>
    internal static IReadOnlySet<int> GroupOf(int characterId)
    {
        var group = PartyRegistry.MembersOf(characterId).ToHashSet();
        // testing.guild retail: the members of its guild as well, as the guilds are held in memory; off: the party alone.
        if (Guild.On && GuildDirectory.Cached(characterId) is { } seat) group.UnionWith(seat.Guild.Members.Select(member => member.CharacterId));
        return group;
    }

    /// <summary>
    /// The one who speaks or asks, against the Contact of each listener: Receive All everybody, Group its party and guild, Friend the
    /// listener's friends, Nothing nobody.
    /// </summary>
    internal sealed class Speaker(int characterId)
    {
        private IReadOnlySet<int>? _group;

        public bool Reaches(int listener)
        {
            if (listener == characterId || !Characters.TryGetValue(listener, out var held) || held.Values is not { } values)
                return true;
            return values.Contact switch
            {
                CommunicationValues.Group => (_group ??= GroupOf(characterId)).Contains(listener),
                CommunicationValues.Friend => held.Friends is not { } friends || friends.Contains(characterId),
                CommunicationValues.Nothing => false,
                _ => true,
            };
        }
    }

    internal static bool Accepts(int listener, int speaker) => new Speaker(speaker).Reaches(listener);

    /// <summary>
    /// The choice of listeners of one say, shout or emote line: <paramref name="hears"/> (the block list's, or null) and Contact.
    /// </summary>
    internal static Func<ScenePresence.ChatPeer, ScenePresence.ChatPeer, bool> Hears(int speakerCharacter,
        Func<ScenePresence.ChatPeer, ScenePresence.ChatPeer, bool>? hears)
    {
        var from = new Speaker(speakerCharacter);
        return (speaker, listener) => from.Reaches(listener.CharacterId) && (hears is null || hears(speaker, listener));
    }

    /// <summary>The tell of a speaker the target does not take: true, answered 6A08 kind 2, and nothing reaches the target.</summary>
    internal static bool TellRefused(GameSessionContext session, ScenePresence.ChatPeer target)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (Accepts(target.CharacterId, session.CharacterId))
            return false;
        ConsoleLog.Info($"communication: Game[{session.ConnectionId}] tell to character {target.CharacterId} not taken (its Contact); 6A08 kind 2.");
        return true;
    }
}
