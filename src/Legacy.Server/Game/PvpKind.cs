namespace Legacy.Server.Game;

/// <summary>
/// The player-versus-player battles that share one room and battle implementation (ArenaProtocol, ArenaMatch): what each kind's task sends
/// and what its room and battle are.
/// </summary>
public sealed record PvpKind(string Name, ushort Task, byte RoomMode, byte ListMode, byte BattleMode, byte Row,
    IReadOnlyList<byte> Maps, int TimeLimitSeconds)
{
    /// <summary>Six minutes on map 17.</summary>
    public static PvpKind Arena { get; } = new("Arena", CityNpcMenus.Arena, ArenaWireCodec.ArenaMode, ArenaWireCodec.ArenaMode,
        16, ArenaWireCodec.TerrainSelection, [ArenaWireCodec.ShuiXianVillage], ArenaWireCodec.ArenaSeconds);

    /// <summary>Confront between factions.</summary>
    public static PvpKind Melee { get; } = new("Melee Confront", CityNpcMenus.Melee, 1, 1, 1, CampaignWorld.ChangBan,
        [0, 9, 19], 11 * 60);

    /// <summary>Confront inside one faction.</summary>
    public static PvpKind Mock { get; } = new("Mock Confront", CityNpcMenus.MockBattle, 0, 0, 0, ArenaWireCodec.TerrainSelection,
        [0, 9, 19], 11 * 60);

    public static IReadOnlyList<PvpKind> All { get; } = [Arena, Melee, Mock];

    public static PvpKind? ForTask(ushort task) => All.FirstOrDefault(kind => kind.Task == task);

    public static PvpKind? ForRoomMode(byte mode) => All.FirstOrDefault(kind => kind.RoomMode == mode);

    /// <summary>The melee type these battles are played as.</summary>
    public const byte Variant = ArenaWireCodec.ConfrontVariant;

    public bool IsArena => ReferenceEquals(this, Arena);

    public int RoomSeconds => IsArena ? ArenaWireCodec.ArenaRoomSeconds : TimeLimitSeconds;
}
