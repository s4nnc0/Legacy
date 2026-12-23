using System.Buffers.Binary;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game;

/// <summary>The Battle Results list of Situation as one picture of the storage.</summary>
internal static class MainCommandRankings
{
    /// <summary>The rows of 14 02.</summary>
    public const int Rows = 50;

    /// <summary>A row of 14 02: u32 place, u32 value, u16 origin, char[31] name, u8 Force, u32 extra.</summary>
    public const int RowLength = 46;

    public const int ListLength = 10 + Rows * RowLength;

    private const int NameLength = 31;

    /// <summary>The age from which a click starts a new read.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(60);

    /// <summary>A character's place (from 0) and victories.</summary>
    internal readonly record struct Standing(int Place, int Victories);

    /// <summary>One camp of a picture: its ready 14 02 with the sequence 0, and the places by character id.</summary>
    internal sealed record Camp(byte[] List, IReadOnlyDictionary<int, Standing> Places);

    /// <summary>The camps 1..3 of a picture; a camp without a character with a victory is absent.</summary>
    internal sealed record Picture(IReadOnlyDictionary<byte, Camp> Camps, int Characters);

    private static readonly Picture Nothing = new(new Dictionary<byte, Camp>(), 0);

    private static volatile Picture _picture = Nothing;
    private static long _started = long.MinValue;
    private static int _reading;
    private static long _reads;

    internal static Func<long> Clock { get; set; } = static () => Environment.TickCount64;

    internal static Action<Action> Background { get; set; } = static work => _ = Task.Run(work);

    internal static Func<IGameRepository, IReadOnlyList<MeleeVictor>> Source { get; set; } = MeleeVictories.Read;

    /// <summary>The picture the pages are answered from.</summary>
    internal static Picture Held => _picture;

    /// <summary>Reads started since the start or the last <see cref="Clear"/>.</summary>
    internal static long Reads => Interlocked.Read(ref _reads);

    /// <summary>Drops the picture, so the next click starts a read (the rule was set again).</summary>
    internal static void Clear()
    {
        _picture = Nothing;
        Volatile.Write(ref _started, long.MinValue);
        Interlocked.Exchange(ref _reads, 0);
    }

    /// <summary>
    /// Starts one read in the background when none runs and the last one started at least <see cref="Lifetime"/> ago; the caller never
    /// waits for it.
    /// </summary>
    internal static void RefreshIfDue(IGameRepository repository)
    {
        if (!Due() || Interlocked.CompareExchange(ref _reading, 1, 0) != 0)
            return;
        var handed = false;
        try
        {
            if (!Due() || !MeleeVictories.Supports(repository))
                return;
            Volatile.Write(ref _started, Clock());
            Interlocked.Increment(ref _reads);
            handed = true;
            Background(() => Refresh(repository));
        }
        finally
        {
            if (!handed)
                Volatile.Write(ref _reading, 0);
        }
    }

    private static bool Due()
    {
        var started = Volatile.Read(ref _started);
        return started == long.MinValue || Clock() - started >= (long)Lifetime.TotalMilliseconds;
    }

    private static void Refresh(IGameRepository repository)
    {
        try
        {
            _picture = Build(Source(repository));
        }
        catch (Exception failure) when (failure is not OutOfMemoryException)
        {
            ConsoleLog.Warning($"Main Commands: the Battle Results list was not read ({failure.GetType().Name}); the last list stays.");
        }
        finally
        {
            Volatile.Write(ref _reading, 0);
        }
    }

    /// <summary>The picture of <paramref name="victors"/>, whatever order they come in.</summary>
    internal static Picture Build(IReadOnlyList<MeleeVictor> victors)
    {
        ArgumentNullException.ThrowIfNull(victors);
        var camps = new Dictionary<byte, Camp>();
        var characters = 0;
        foreach (var group in victors.Where(victor => victor.Victories > 0).GroupBy(victor => CityForceRecords.CampOf(victor.Force)))
        {
            // A Force outside the three camps has no list.
            if (group.Key == 0)
                continue;
            var ordered = group.OrderByDescending(victor => victor.Victories).ThenBy(victor => victor.CharacterId).ToArray();
            var places = new Dictionary<int, Standing>(ordered.Length);
            var place = 0;
            for (var index = 0; index < ordered.Length; index++)
            {
                if (index == 0 || ordered[index].Victories != ordered[index - 1].Victories)
                    place = index;
                places[ordered[index].CharacterId] = new Standing(place, ordered[index].Victories);
            }
            camps[group.Key] = new Camp(BuildList(ordered, places), places);
            characters += ordered.Length;
        }
        return new Picture(camps, characters);
    }

    /// <summary>S2C 14 02: sequence, result 1 and fifty rows with no length before them.</summary>
    private static byte[] BuildList(IReadOnlyList<MeleeVictor> ordered, Dictionary<int, Standing> places)
    {
        var packet = new byte[ListLength];
        BinaryPrimitives.WriteUInt16BigEndian(packet, MainCommandPages.RankingList);
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(6), 1);
        for (var index = 0; index < Math.Min(Rows, ordered.Count); index++)
        {
            var victor = ordered[index];
            var row = packet.AsSpan(10 + index * RowLength, RowLength);
            // The bare name and its origin, from which the client writes "name.text", as a line of the town's chat has them.
            var (name, origin) = TownChat.LineOf(Named(victor));
            BinaryPrimitives.WriteInt32BigEndian(row, places[victor.CharacterId].Place);
            BinaryPrimitives.WriteInt32BigEndian(row[4..], victor.Victories);
            BinaryPrimitives.WriteUInt16BigEndian(row[8..], origin);
            // At most 30 bytes, so the field always ends in a NUL; the Force (+41) is read for the lists 31..34 only, the extra (+42) is 0.
            name.AsSpan(0, Math.Min(name.Length, NameLength - 1)).CopyTo(row.Slice(10, NameLength));
        }
        return packet;
    }

    /// <summary>The fields of a character that its shown name is made of.</summary>
    private static Character Named(MeleeVictor victor) => new(victor.CharacterId, 0, victor.Name, victor.Origin, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, (byte)Math.Clamp(victor.ServerId, 0, byte.MaxValue), 0, default);
}
