using System.Buffers.Binary;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Game;

/// <summary><see cref="TownForceTableTestingRule"/>: the force table under the place name at the top left of a plaza or a house.</summary>
public static class TownForceTable
{
    public const int PairCountOffset = 51;
    public const int MaximumRows = 5;
    public const int Cells = 30;
    public const int RoomStateLength = 140;
    private const int ResultOffset = 6;
    private const int PartyCountOffset = 50;
    private const int SettingsLength = 9;

    /// <summary>What <see cref="Insert"/> did with an answer.</summary>
    public enum Outcome
    {
        /// <summary>The rows are in the copy.</summary>
        Inserted,

        /// <summary>Nothing to insert: no rows, a negative result, or wire 51 carries rows already.</summary>
        Skipped,

        /// <summary>The answer is not one the client reads as before the rows; it is sent as it is.</summary>
        Refused,
    }

    /// <summary>The rule every Game answer is sent under (set once at start, in both roles).</summary>
    public static TownForceTableTestingRule Rule { get; private set; } = TownForceTableTestingRule.Off;

    /// <summary>The test of the hook: false under off.</summary>
    public static bool On => Rule != TownForceTableTestingRule.Off;

    /// <summary>The rows the answers carry, (count of 30 cells, force id) in the client's order; empty under off.</summary>
    public static IReadOnlyList<(int Count, int Id)> Rows => _rows;

    private static (int Count, int Id)[] _rows = [];

    public static void Use(TownForceTableTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException(
                $"testing.townForceTable must be {TownForceTableTestingRules.Allowed}; the configuration gives {rule:D}.");
        var rows = RowsFor(rule);
        Check(rows);
        _rows = rows;
        Rule = rule;
    }

    /// <summary>The start line's text.</summary>
    public static string StartLine(TownForceTableTestingRule rule) => rule == TownForceTableTestingRule.CampaignWorld
        ? $"Town force table: CampaignWorld (03:01 carries the Campaign world's rows (force id:count of 30 cells) at wire 51: " +
          $"{Describe(RowsFor(rule))}; the client draws them under the place name in plazas and houses)."
        : "Town force table: Off (03:01 carries no rows, wire 51 = 0).";

    private static (int Count, int Id)[] RowsFor(TownForceTableTestingRule rule) =>
        rule == TownForceTableTestingRule.CampaignWorld ? RowsOf(CampaignWorld.Preview) : [];

    public static (int Count, int Id)[] RowsOf(CampaignWorld world)
    {
        ArgumentNullException.ThrowIfNull(world);
        var cities = new int[4];
        var owned = 0;
        foreach (var city in world.Cities)
        {
            if (city.Owner == 0)
                continue;
            owned++;
            var id = IdOf(city.Owner);
            if (id > 0)
                cities[id]++;
        }
        var rows = new List<(int Count, int Id)>();
        for (var id = 1; id < cities.Length; id++)
            if (cities[id] > 0)
                rows.Add((CountOf(cities[id], owned), id));
        rows.Sort(static (a, b) => a.Count != b.Count ? b.Count.CompareTo(a.Count) : a.Id.CompareTo(b.Id));
        return rows.Count > MaximumRows ? rows.GetRange(0, MaximumRows).ToArray() : rows.ToArray();
    }

    /// <summary>The row id of a force: the camp 03:01 wire 27 gives (13 and 1 -> 1, 2 -> 2, 3 -> 3), 0 for any other force.</summary>
    public static int IdOf(int force) => force switch
    {
        13 => 1,
        >= 1 and <= 3 => force,
        _ => 0,
    };

    public static int CountOf(int cities, int owned) => Math.Clamp((60 * cities + owned) / (2 * owned), 1, Cells);

    /// <summary>
    /// The client's group of a row id: 0 Wei, 1 Wu, 2 Shu, 3 Han, 4 Yuan Shao; -1 for an id the drawer skips or stops at.
    /// </summary>
    public static int ClientGroupOf(int id) => id switch
    {
        1 or 5 or 13 => 0,
        2 or 6 or 7 or 8 => 1,
        3 or 9 => 2,
        4 or 10 or 11 or 20 => 3,
        12 => 4,
        _ => -1,
    };

    /// <summary>
    /// Rows the client draws as they are: at most five (its two arrays of five), each id in a group of its own, each count 1..30.
    /// </summary>
    public static bool Valid(IReadOnlyList<(int Count, int Id)> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count > MaximumRows)
            return false;
        var seen = 0;
        for (var i = 0; i < rows.Count; i++)
        {
            var (count, id) = rows[i];
            var group = ClientGroupOf(id);
            if (group < 0 || count < 1 || count > Cells || (seen & 1 << group) != 0)
                return false;
            seen |= 1 << group;
        }
        return true;
    }

    /// <summary>Refuses rows the client cannot draw as they are.</summary>
    public static void Check(IReadOnlyList<(int Count, int Id)> rows)
    {
        if (!Valid(rows))
            throw new InvalidDataException($"testing.townForceTable: rows the client cannot draw ({Describe(rows)}).");
    }

    /// <summary>"id:count id:count...", the client's order.</summary>
    public static string Describe(IReadOnlyList<(int Count, int Id)> rows) =>
        rows.Count == 0 ? "none" : string.Join(" ", rows.Select(row => $"{row.Id}:{row.Count}"));

    /// <summary>A copy of a 140-byte 03:01 answer with <paramref name="rows"/>.</summary>
    public static Outcome Insert(byte[] packet, IReadOnlyList<(int Count, int Id)> rows, out byte[] result)
    {
        ArgumentNullException.ThrowIfNull(packet);
        ArgumentNullException.ThrowIfNull(rows);
        result = packet;
        if (packet.Length != RoomStateLength || BinaryPrimitives.ReadUInt16BigEndian(packet) != (ushort)GameOpcode.RoomState)
            return Outcome.Refused;
        var n = rows.Count;
        if (n == 0 || BinaryPrimitives.ReadInt32BigEndian(packet.AsSpan(ResultOffset)) < 0 || packet[PairCountOffset] != 0)
            return Outcome.Skipped;
        var settings = ClientDisplaySettings.SettingsOffset(packet);
        if (!Valid(rows) || packet[PartyCountOffset] > 1 || settings < 0 || settings + SettingsLength + 2 * n > RoomStateLength)
            return Outcome.Refused;
        var patched = new byte[RoomStateLength];
        packet.AsSpan(0, PairCountOffset).CopyTo(patched);
        patched[PairCountOffset] = (byte)n;
        for (var i = 0; i < n; i++)
        {
            patched[PairCountOffset + 1 + 2 * i] = (byte)rows[i].Count;
            patched[PairCountOffset + 2 + 2 * i] = (byte)rows[i].Id;
        }
        packet.AsSpan(PairCountOffset + 1, RoomStateLength - (PairCountOffset + 1) - 2 * n)
            .CopyTo(patched.AsSpan(PairCountOffset + 1 + 2 * n));
        var moved = settings + SettingsLength - (PairCountOffset + 1);
        if (ClientDisplaySettings.SettingsOffset(patched) != settings + 2 * n ||
            !patched.AsSpan(PairCountOffset + 1 + 2 * n, moved).SequenceEqual(packet.AsSpan(PairCountOffset + 1, moved)))
            return Outcome.Refused;
        result = patched;
        return Outcome.Inserted;
    }

    /// <summary>The answer with the rows in its first 03:01 of the request's sequence (every other packet and frame as it is).</summary>
    public static GameProtocolResult Apply(GameSessionContext session, ReadOnlySpan<byte> request, GameProtocolResult response)
    {
        if (request.Length < 6 || (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(request) != GameOpcode.RoomState)
            return response;
        var sequence = request.Slice(2, 4);
        var rows = _rows;
        for (var f = 0; f < response.Frames.Count; f++)
        {
            var frame = response.Frames[f];
            for (var p = 0; p < frame.Packets.Count; p++)
            {
                var packet = frame.Packets[p];
                if (packet.Length < 6 || BinaryPrimitives.ReadUInt16BigEndian(packet) != (ushort)GameOpcode.RoomState ||
                    !packet.AsSpan(2, 4).SequenceEqual(sequence))
                    continue;
                var outcome = Insert(packet, rows, out var patched);
                if (outcome == Outcome.Refused)
                    ConsoleLog.Warning($"Game[{session.ConnectionId}] 0x0301: force table not inserted ({packet.Length} bytes, " +
                        $"wire 50 = {(packet.Length > PartyCountOffset ? packet[PartyCountOffset] : -1)}, " +
                        $"settings at {ClientDisplaySettings.SettingsOffset(packet)}).");
                if (outcome != Outcome.Inserted)
                    return response;
                ConsoleLog.Info($"Game[{session.ConnectionId}] 0x0301: force table N={rows.Length} ({Describe(rows)}) at wire {PairCountOffset}.");
                var packets = frame.Packets.ToArray();
                packets[p] = patched;
                var frames = response.Frames.ToArray();
                frames[f] = frame with { Packets = packets };
                return new(frames);
            }
        }
        return response;
    }
}
