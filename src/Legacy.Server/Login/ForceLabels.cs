using System.Buffers.Binary;
using System.Net;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Game.Scenario;

namespace Legacy.Server.Login;

/// <summary>
/// <see cref="ForceLabelsTestingRule"/> kingdoms: the Force step of World Selection lists Wu, Shu, Wei for a new character of scenario 10,
/// the panels stay its rulers'.
/// </summary>
public static class ForceLabels
{
    /// <summary>The key both worlds of scenario 10 carry (the server id of every 02:07 record).</summary>
    public const ushort Key = ServerListKeys.ServerIdKey;

    /// <summary>The last force a list item has a text for.</summary>
    public const int LastLabelForce = 38;

    /// <summary>The force records of a world: 1347 B body at 201 + 30 x 9, 5 x 12 B.</summary>
    public const int ForceData = 201 + 30 * 9, ForceRecords = 5;

    /// <summary>The tail of a world record.</summary>
    public const int TailData = WorldSelection.RecordLength - 7;

    private static ForceLabelsTestingRule _rule = ForceLabelsTestingRule.Rulers;

    /// <summary>The rule of the process (<see cref="Apply"/>).</summary>
    public static ForceLabelsTestingRule Rule => _rule;

    /// <summary>Whether the Force step lists the kingdoms: kingdoms under retail with scenario 10, and nothing else.</summary>
    public static bool Active => _rule == ForceLabelsTestingRule.Kingdoms && ScenarioTen.Active;

    /// <summary>Whether the 02:03 reply of <paramref name="presentation"/> carries the two worlds.</summary>
    public static bool Uses(LoginPresentation presentation) => _rule == ForceLabelsTestingRule.Kingdoms && WorldSelection.Uses(presentation);

    public static void Use(ForceLabelsTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.forceLabels must be rulers or kingdoms; the configuration gives {rule:D}.");
        _rule = rule;
    }

    /// <summary>
    /// The list world's force of a panel force: Cao Cao 5 -> 1 (31:1 Wei), Sun Ce 7 -> 2 (31:2 Wu), Liu Bei 9 -> 3 (31:3 Shu); 0 for
    /// another.
    /// </summary>
    public static byte LabelOf(byte force) => ScenarioTen.CampOf(force);

    /// <summary>
    /// The players' u32 of a force record: Sun Ce 1, Liu Bei 2, Cao Cao 3, so the list reads Wu, Shu, Wei; 0 for another.
    /// </summary>
    public static uint PlayersOf(byte force) => force switch
    {
        ScenarioTen.SunCe => 1,
        ScenarioTen.LiuBei => 2,
        ScenarioTen.CaoCao => 3,
        _ => 0,
    };

    /// <summary>
    /// The forces a new character may be created with: the panels' 5, 7, 9 (the draft takes the force of the first world).
    /// </summary>
    public static bool Creatable(byte force) => Array.IndexOf(ScenarioTen.ForceTable(), force) >= 0;

    public static IReadOnlyList<byte[]> Records(LoginPresentation presentation)
    {
        var standard = WorldSelection.Records(presentation);
        var panels = standard[0].ToArray();
        for (var record = 0; record < ForceRecords; record++)
        {
            var at = ForceData + record * WorldSelection.ForceRecordLength;
            if (PlayersOf(panels[at + 8]) is var players and > 0)
                BinaryPrimitives.WriteUInt32BigEndian(panels.AsSpan(at), players);
        }
        var list = panels.ToArray();
        for (var record = 0; record < ForceRecords; record++)
        {
            var at = ForceData + record * WorldSelection.ForceRecordLength + 8;
            list[at] = LabelOf(list[at]);
        }
        panels.AsSpan(TailData, 6).Clear();
        return [panels, list, .. standard.Skip(1)];
    }

    /// <summary>
    /// The bounds of the client on the two worlds' reply, checked at the start and on every reply (throws
    /// <see cref="InvalidOperationException"/>): 2..15 worlds of 1454 B, no key 0; world 0 scenario 10 with the key 1, open (bytes 10, 11 =
    /// 0 and fewer players than the capacity on every force record), its tail u32 and u16 at 0; world 1 with the key 1, byte for byte world
    /// 0 but for the force bytes and the tail, its tail above 0, each force the label of world 0's in the same record (0 for 0, 1..38
    /// else); the first world of every key has its forces among its scenario's rows; world 0 has an endpoint out of maintenance for the
    /// server id and for each of its forces.
    /// </summary>
    public static void Check(IReadOnlyList<byte[]> records)
    {
        ArgumentNullException.ThrowIfNull(records);
        if (records.Count is < 2 or > WorldSelection.MaximumWorlds)
            throw Refused($"{records.Count} worlds; the two worlds of the key {Key} and the closed ones are 2..{WorldSelection.MaximumWorlds}");
        for (var index = 0; index < records.Count; index++)
            if (records[index].Length != WorldSelection.RecordLength)
                throw Refused($"world {index} is {records[index].Length} B, the client reads {WorldSelection.RecordLength}");
        var keys = records.Select(record => BinaryPrimitives.ReadUInt16BigEndian(record)).ToArray();
        if (keys.Any(key => key == 0))
            throw Refused("a world has the key 0");
        var panels = records[0];
        var list = records[1];
        if (keys[0] != Key || keys[1] != Key || panels[8] != ScenarioTen.ScenarioId || list[8] != panels[8] || list[9] != panels[9])
            throw Refused($"worlds 0 and 1 must be scenario 10 with the key {Key} and one world byte");

        // The first world of each key: its forces are its scenario's rows.
        foreach (var key in keys.Distinct())
        {
            var first = records[Array.IndexOf(keys, key)];
            if (Array.IndexOf(WorldSelection.Order, first[8]) < 0)
                throw Refused($"the first world of the key {key} is scenario {first[8]}, which the client has no rows for");
            var rows = WorldSelection.ForcesOf(first[8]);
            foreach (var force in ForcesOf(first))
                if (force != 0 && Array.IndexOf(rows, force) < 0)
                    throw Refused($"force {force} of the first world of the key {key} is none of scenario {first[8]}'s rows");
        }

        // State 0x1C looks in world 0 for the server id after 02:01 and for the force picked after 02:09.
        foreach (var key in ForcesOf(panels).Where(force => force != 0).Prepend((byte)ServerListKeys.ServerIdKey))
        {
            var endpoint = Enumerable.Range(0, WorldSelection.EndpointSlots).Select(record => WorldSelection.BodyLength + record * WorldSelection.EndpointLength)
                .Where(at => panels[at + 8] == key).DefaultIfEmpty(-1).First();
            if (endpoint < 0 || panels[endpoint + 9] != 0)
                throw Refused($"world 0 has no open endpoint for the key {key} (state 0x1C: a text and the title; use serverListKeys forces)");
        }

        for (var record = 0; record < ForceRecords; record++)
        {
            var at = ForceData + record * WorldSelection.ForceRecordLength;
            if (panels[at + 10] != 0 || panels[at + WorldSelection.UnitedByte] != 0 ||
                BinaryPrimitives.ReadUInt32BigEndian(panels.AsSpan(at)) >= BinaryPrimitives.ReadUInt32BigEndian(panels.AsSpan(at + 4)))
                throw Refused($"force record {record} of world 0 is not open (bytes 10, 11, players below the capacity)");
        }
        if (BinaryPrimitives.ReadUInt32BigEndian(panels.AsSpan(TailData)) != 0 || BinaryPrimitives.ReadUInt16BigEndian(panels.AsSpan(TailData + 4)) != 0)
            throw Refused("the tail of world 0 is not 0: the client would give the list world 0 and its rulers");
        if (BinaryPrimitives.ReadUInt32BigEndian(list.AsSpan(TailData)) == 0 || BinaryPrimitives.ReadUInt16BigEndian(list.AsSpan(TailData + 4)) == 0)
            throw Refused("the tail of world 1 is 0: the client would give the list world 0 and its rulers");

        var forceBytes = Enumerable.Range(0, ForceRecords).Select(record => ForceData + record * WorldSelection.ForceRecordLength + 8).ToHashSet();
        for (var offset = 0; offset < TailData; offset++)
        {
            if (forceBytes.Contains(offset))
            {
                var label = list[offset];
                if (panels[offset] == 0 ? label != 0 : label != LabelOf(panels[offset]) || label is 0 or > LastLabelForce)
                    throw Refused($"force byte {offset} of world 1 is {label}, the label of world 0's {panels[offset]} is {LabelOf(panels[offset])} (one item a panel)");
            }
            else if (list[offset] != panels[offset])
                throw Refused($"byte {offset} of world 1 differs from world 0 (the list's item k must be panel k)");
        }
        if (ListWorld(records, Key) != 1)
            throw Refused($"the client takes world {ListWorld(records, Key)} for the key {Key}, not world 1");

        var players = Enumerable.Range(0, ForceRecords).Where(record => panels[ForceData + record * WorldSelection.ForceRecordLength + 8] != 0)
            .Select(record => BinaryPrimitives.ReadUInt32BigEndian(panels.AsSpan(ForceData + record * WorldSelection.ForceRecordLength))).ToArray();
        var order = SortedForces(list).Where(force => force != 0).ToArray();
        if (players.Distinct().Count() != players.Length || !order.SequenceEqual(new[] { LabelOf(ScenarioTen.SunCe), LabelOf(ScenarioTen.LiuBei), LabelOf(ScenarioTen.CaoCao) }))
            throw Refused($"the list's order is {string.Join(", ", order)}, not Wu 2, Shu 3, Wei 1 by different players' u32");

        var closed = new HashSet<ushort>();
        for (var index = 2; index < records.Count; index++)
        {
            var world = records[index];
            if (keys[index] == Key || !closed.Add(keys[index]))
                throw Refused($"world {index} has the key {keys[index]}, which is {Key} or another closed world's");
            for (var record = 0; record < ForceRecords; record++)
                if (world[ForceData + record * WorldSelection.ForceRecordLength + WorldSelection.UnitedByte] != 1)
                    throw Refused($"force record {record} of world {index} (scenario {world[8]}) is not closed (byte 11)");
            if (BinaryPrimitives.ReadUInt32BigEndian(world.AsSpan(TailData)) == 0 || BinaryPrimitives.ReadUInt16BigEndian(world.AsSpan(TailData + 4)) == 0)
                throw Refused($"the tail of world {index} is 0");
        }
    }

    /// <summary>The five force bytes of a world record, in its order.</summary>
    public static byte[] ForcesOf(byte[] world) =>
        [.. Enumerable.Range(0, ForceRecords).Select(record => world[ForceData + record * WorldSelection.ForceRecordLength + 8])];

    public static int ListWorld(IReadOnlyList<byte[]> records, ushort key)
    {
        for (var index = 0; index < Math.Min(records.Count, WorldSelection.MaximumWorlds); index++)
        {
            var world = records[index];
            if (BinaryPrimitives.ReadUInt32BigEndian(world.AsSpan(TailData)) > 0 && BinaryPrimitives.ReadUInt16BigEndian(world.AsSpan(TailData + 4)) > 0 &&
                BinaryPrimitives.ReadUInt16BigEndian(world) == key)
                return index;
        }
        return 0;
    }

    public static byte[] SortedForces(byte[] world)
    {
        var records = Enumerable.Range(0, ForceRecords).Select(record =>
        {
            var at = ForceData + record * WorldSelection.ForceRecordLength;
            return (Force: world[at + 8], Players: BinaryPrimitives.ReadUInt32BigEndian(world.AsSpan(at)), Shut: world[at + 10] != 0 || world[at + 11] != 0);
        }).ToArray();
        static int Compare((byte Force, uint Players, bool Shut) p, (byte Force, uint Players, bool Shut) q)
        {
            var (a, b) = (p.Force == 0 ? 1 : 0, q.Force == 0 ? 1 : 0);
            if (a != b)
                return a - b;
            (a, b) = (p.Shut ? 1 : 0, q.Shut ? 1 : 0);
            if (a != b)
                return a - b;
            return unchecked((int)(p.Players - q.Players));
        }
        for (var high = records.Length - 1; high > 0; high--)
        {
            var max = 0;
            for (var probe = 1; probe <= high; probe++)
                if (Compare(records[probe], records[max]) > 0)
                    max = probe;
            (records[max], records[high]) = (records[high], records[max]);
        }
        return [.. records.Select(record => record.Force)];
    }

    public static void Apply(ServerOptions options, IPAddress advertisedGameAddress)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(advertisedGameAddress);
        Use(options.Testing.ForceLabels);
        var presentation = new LoginPresentation(options.LoginPresentation.ScenarioId, options.LoginPresentation.WorldId, advertisedGameAddress,
            checked((ushort)options.Game.Port), options.LoginPresentation.Notice, "");
        if (!Uses(presentation))
        {
            ConsoleLog.Info($"Force labels: {_rule} (" + (_rule == ForceLabelsTestingRule.Kingdoms
                ? "no effect: only testing.progression retail with scenario 10 lists the kingdoms; the 02:03 reply does not change"
                : "the Force step names the rulers, the 02:03 reply does not change") + ").");
            return;
        }
        var records = Records(presentation);
        Check(records);
        ConsoleLog.Info(StartLine(records.Count));
    }

    /// <summary>The start line under kingdoms.</summary>
    public static string StartLine(int worlds) =>
        $"Force labels: {ForceLabelsTestingRule.Kingdoms} (02:03 World Selection: {worlds} worlds; key {Key} twice, world 0 scenario 10" +
        " of the forces 5 Cao Cao, 7 Sun Ce, 9 Liu Bei with its tail at 0 for the panels, world 1 the same with 1, 2, 3 for the " +
        "Force list: Wu, Shu, Wei (players 1, 2, 3); the Server step lists Inferno twice; a creation with a force other than 5, 7, 9 is refused).";

    /// <summary>The line of a refused creation.</summary>
    public static string RefusalLine(long connectionId, int accountId, byte force) =>
        $"Login[{connectionId}] character creation refused (Account: {accountId}, Force: {force}): testing.forceLabels kingdoms creates only " +
        "the forces 5, 7, 9 of the panels' world; the client's draft takes them from world 0.";

    private static InvalidOperationException Refused(string what) => new($"02:03 World Selection (forceLabels kingdoms): {what}.");
}
