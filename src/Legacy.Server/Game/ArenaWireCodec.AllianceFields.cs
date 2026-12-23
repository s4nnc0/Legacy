namespace Legacy.Server.Game;

/// <summary>The alliance fields of a room configuration.</summary>
public static partial class ArenaWireCodec
{
    internal const int AllianceFlagOffset = 64;

    internal const int AllianceFlagLength = 4;

    internal const int AllianceListsOffset = 97;

    internal const int AllianceListsLength = 10;

    /// <summary>Whether a room of <paramref name="mode"/> gets the alliance fields cleared: Mock (0), Melee (1) and Arena (16).</summary>
    internal static bool ClearsAllianceFields(byte mode) =>
        mode == PvpKind.Mock.RoomMode || mode == PvpKind.Melee.RoomMode || mode == ArenaMode;

    /// <summary>Wire 64..67 and 97..106 of a room configuration of a Mock, Melee or Arena room set to 0.</summary>
    internal static void ClearAllianceFields(byte[] configuration, byte mode)
    {
        if (!ClearsAllianceFields(mode) || configuration.Length < AllianceListsOffset + AllianceListsLength)
            return;
        configuration.AsSpan(AllianceFlagOffset, AllianceFlagLength).Clear();
        configuration.AsSpan(AllianceListsOffset, AllianceListsLength).Clear();
    }
}
