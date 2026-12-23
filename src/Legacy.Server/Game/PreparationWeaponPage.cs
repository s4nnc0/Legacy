using Legacy.Server.Battle;
using Legacy.Server.Domain;
using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

/// <summary>The Battle Preparations weapon page with loans.</summary>
public static class PreparationWeaponPage
{
    public const int MaximumRows = 71;
    private const int LoanInstanceBase = 1_000_000_000;

    public sealed record Row(WeaponInstance Instance, ClientWeaponDefinition Definition, bool Loan);

    /// <summary>A row for a lent weapon: a fresh copy that exists only on this page.</summary>
    public static Row Loan(ClientWeaponDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return new Row(WeaponInstance.CreateFresh(LoanInstanceBase + definition.CatalogId, definition.CatalogId, definition.Rank),
            definition, true);
    }

    public static (byte[] Packet, IReadOnlyDictionary<byte, ArenaRoomRegistry.IssuedWeapon> Tokens) Build(int sequence,
        IReadOnlyList<Row> rows, ushort task = CityMainCommands.WeaponsTask, byte status = ArenaWireCodec.PreparationMode)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count > MaximumRows)
            throw new ArgumentException($"A Battle Preparations page holds at most {MaximumRows} weapons.", nameof(rows));
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, GameOpcode.SceneTaskData);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        writer.WriteUInt16(task);
        writer.WriteByte(status);
        writer.WriteInt32(rows.Count);
        writer.WriteInt32(ClientWeaponCatalog.ArmoryWireCapacity);
        writer.WriteBytes(new byte[7]);
        var tokens = new Dictionary<byte, ArenaRoomRegistry.IssuedWeapon>(rows.Count);
        for (var index = 0; index < rows.Count; index++)
        {
            var row = rows[index];
            var token = checked((byte)(index + 1));
            var definition = row.Definition.IsReleased ? row.Definition : row.Definition with { Availability = 1 };
            writer.WriteBytes(ArmoryWireCodec.BuildRecord(token, new ArmoryRosterEntry(WeaponUsageRule.Project(WeaponUpgradeValues.Project(row.Instance)), definition)));
            tokens[token] = new ArenaRoomRegistry.IssuedWeapon(row.Loan ? 0 : row.Instance.Id, row.Definition.CatalogId);
        }
        writer.WriteByte(ArmoryWireCodec.EndMarker);
        return (writer.ToArray(), tokens);
    }
}
