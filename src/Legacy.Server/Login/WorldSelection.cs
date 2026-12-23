using System.Buffers.Binary;
using Legacy.Server.Game.Scenario;
using Legacy.Server.Protocol;

namespace Legacy.Server.Login;

/// <summary>The 02:03 reply under testing.progression retail with scenario 10 (<see cref="ScenarioTen"/>).</summary>
public static class WorldSelection
{
    /// <summary>
    /// The scenarios of World Selection in the order of the reply: the open one, then the client's others by ascending id.
    /// </summary>
    public static readonly byte[] Order = [ScenarioTen.ScenarioId, 1, 2, 3, 4, 5, 6, 7, 8, 9, 100];

    /// <summary>The worlds the session holds; a 16th is written past them.</summary>
    public const int MaximumWorlds = 15;

    /// <summary>The world record the client reads: 1347 B body, ten endpoint records, the tail.</summary>
    public const int RecordLength = BodyLength + EndpointSlots * EndpointLength + 4 + 2 + 1;

    public const int BodyLength = 201 + 30 * 9 + 5 * ForceRecordLength + 16 * 51;
    public const int EndpointSlots = 10, EndpointLength = 10, ForceRecordLength = 12;

    /// <summary>Byte 11 of a force record: 1 = the land of the scenario has been united (text 0:555), the force cannot be chosen.</summary>
    public const int UnitedByte = 11;

    /// <summary>Whether the 02:03 reply of <paramref name="presentation"/> is World Selection's: retail with scenario 10.</summary>
    public static bool Uses(LoginPresentation presentation) =>
        ScenarioTen.Active && presentation.ScenarioId == ScenarioTen.ScenarioId;

    /// <summary>The forces of a scenario in the order of the client's rows of the force panel.</summary>
    public static byte[] ForcesOf(byte scenarioId) => scenarioId == 100 ? [5, 9] : LoginWireCodec.ScenarioForces(scenarioId);

    /// <summary>Start of a scenario's world (days since 01/01/180).</summary>
    public static ushort StartOf(byte scenarioId) => scenarioId switch
    {
        10 => 5220,
        7 => 4050,
        8 => 11220,
        9 => 14940,
        _ => 0,
    };

    /// <summary>Current Time of a world (Server step).</summary>
    public static ushort CurrentTimeOf(byte scenarioId) => scenarioId == 9 ? (ushort)22110 : StartOf(scenarioId);

    /// <summary>The 02:03 reply: result 1, the count, then each world as a u16 length and its 1454 B record.</summary>
    public static byte[] BuildServerList(LoginPresentation presentation, int sequence)
    {
        // testing.forceLabels kingdoms: world 0 for the panels, world 1 for the Force list's Wu / Shu / Wei (ForceLabels).
        var records = ForceLabels.Uses(presentation) ? ForceLabels.Records(presentation) :
        Records(presentation);
        if (ForceLabels.Uses(presentation)) ForceLabels.Check(records); else
        Check(records);
        var writer = new NetworkPacketWriter();
        LoginWireCodec.WriteOpcode(writer, LoginOpcode.ServerList);
        writer.WriteInt32(sequence);
        writer.WriteInt32(1);
        writer.WriteByte(checked((byte)records.Count));
        foreach (var record in records)
        {
            writer.WriteUInt16(checked((ushort)record.Length));
            writer.WriteBytes(record);
        }
        return writer.ToArray();
    }

    /// <summary>The world records in the order of <see cref="Order"/>; the world key is the position, from 1.</summary>
    public static IReadOnlyList<byte[]> Records(LoginPresentation presentation)
    {
        var endpoints = Endpoints(presentation);
        var records = new List<byte[]>(Order.Length);
        for (var index = 0; index < Order.Length; index++)
            records.Add(Record((ushort)(index + 1), Order[index], open: index == 0, presentation.WorldId, endpoints));
        return records;
    }

    private static byte[] Record(ushort key, byte scenarioId, bool open, byte worldId, byte[] endpoints)
    {
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(key);
        writer.WriteUInt16(StartOf(scenarioId));
        writer.WriteUInt16(CurrentTimeOf(scenarioId));
        writer.WriteInt16(0);
        writer.WriteByte(scenarioId);
        writer.WriteByte(worldId);
        writer.WriteBytes(new byte[8 + 125 + 50 + 8]);

        for (var index = 0; index < 30; index++)
            writer.WriteBytes(new byte[9]);

        var forces = ForcesOf(scenarioId);
        for (var index = 0; index < 5; index++)
        {
            writer.WriteInt32(1);
            writer.WriteInt32(100);
            writer.WriteByte(index < forces.Length ? forces[index] : (byte)0);
            writer.WriteByte(0);
            writer.WriteByte(0);
            writer.WriteByte(open ? (byte)0 : (byte)1);
        }

        for (var row = 0; row < 16; row++)
        {
            writer.WriteInt16((short)row);
            writer.WriteByte((byte)row);
            for (var column = 0; column < 16; column++)
            {
                // The open world: the generals of 5, 7, 9 with the ruler first; a closed world keeps the records of the scenarios before,
                // its forces are refused by byte 11.
                writer.WriteByte(open ? ScenarioTen.OfficerAt(row, column) : (byte)(column % 9 + 1));
                writer.WriteInt16((short)(column + 1));
            }
        }

        writer.WriteBytes(endpoints);
        writer.WriteInt32(1);
        writer.WriteInt16(2);
        writer.WriteByte(3);
        return writer.ToArray();
    }

    /// <summary>The ten endpoint records of every world.</summary>
    private static byte[] Endpoints(LoginPresentation presentation)
    {
        var writer = new NetworkPacketWriter();
        var address = presentation.AdvertisedGameAddress.GetAddressBytes();
        var keys = ServerListKeys.ByForce ? ServerListKeys.For(presentation.ScenarioId) : null;
        for (var index = 0; index < ServerListKeys.EndpointCount; index++)
        {
            writer.WriteBytes(address);
            writer.WriteUInt16(presentation.GamePort);
            writer.WriteInt16(0);
            writer.WriteByte(keys is not null ? keys[index] : (byte)(index + 1));
            writer.WriteByte(0);
        }
        writer.WriteBytes(new byte[(EndpointSlots - ServerListKeys.EndpointCount) * EndpointLength]);
        return writer.ToArray();
    }

    /// <summary>
    /// The bounds of the client, checked on every reply: 1..15 worlds of 1454 B; world keys not 0 and all different, the open one first
    /// with key 1.
    /// </summary>
    public static void Check(IReadOnlyList<byte[]> records)
    {
        if (records.Count is < 1 or > MaximumWorlds)
            throw new InvalidOperationException($"02:03 World Selection: {records.Count} worlds, the client holds 1..{MaximumWorlds}.");
        var keys = new HashSet<ushort>();
        for (var index = 0; index < records.Count; index++)
        {
            var record = records[index];
            if (record.Length != RecordLength)
                throw new InvalidOperationException($"02:03 World Selection: world {index} is {record.Length} B, the client reads {RecordLength}.");
            var key = BinaryPrimitives.ReadUInt16BigEndian(record);
            if (key == 0 || !keys.Add(key))
                throw new InvalidOperationException($"02:03 World Selection: world {index} has the key {key}, which is 0 or another world's.");
            var scenarioId = record[8];
            if (Array.IndexOf(Order, scenarioId) < 0)
                throw new InvalidOperationException($"02:03 World Selection: world {index} is scenario {scenarioId}, which the client has no rows for.");
            var open = index == 0;
            if (open && (key != 1 || scenarioId != ScenarioTen.ScenarioId))
                throw new InvalidOperationException("02:03 World Selection: the first world must be scenario 10 with the key 1.");
            var rows = ForcesOf(scenarioId);
            for (var force = 0; force < 5; force++)
            {
                var at = 201 + 30 * 9 + force * ForceRecordLength;
                var value = record[at + 8];
                if (value != 0 && Array.IndexOf(rows, value) < 0)
                    throw new InvalidOperationException($"02:03 World Selection: force {value} of scenario {scenarioId} is none of its rows.");
                if (record[at + UnitedByte] != (open ? 0 : 1) || (open && (record[at + 10] != 0 ||
                        BinaryPrimitives.ReadUInt32BigEndian(record.AsSpan(at)) >= BinaryPrimitives.ReadUInt32BigEndian(record.AsSpan(at + 4)))))
                    throw new InvalidOperationException($"02:03 World Selection: force record {force} of scenario {scenarioId} is not {(open ? "open" : "closed")}.");
            }
            if (BinaryPrimitives.ReadUInt32BigEndian(record.AsSpan(RecordLength - 7)) == 0 || BinaryPrimitives.ReadUInt16BigEndian(record.AsSpan(RecordLength - 3)) == 0)
                throw new InvalidOperationException($"02:03 World Selection: the tail of world {index} is 0.");
        }
    }

    /// <summary>The start line's part.</summary>
    public static string StartLine() =>
        $"02:03 World Selection: {Order.Length} scenarios ({string.Join(", ", Order)}), {ScenarioTen.ScenarioId} open with key 1, " +
        $"the others closed (byte 11 of every force record); world records of {RecordLength} B.";
}
