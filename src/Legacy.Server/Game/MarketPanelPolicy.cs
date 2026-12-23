using System.Buffers.Binary;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.World;

namespace Legacy.Server.Game;

public static class MarketPanelPolicy
{
    private const int LoggedBytes = 192;

    private static MarketPanelTestingRule _rule = MarketPanelTestingRule.SwallowFirst;

    public static MarketPanelTestingRule Rule => _rule;

    public static void Use(MarketPanelTestingRule rule) => _rule = rule;

    public static bool YieldsUnknown => _rule == MarketPanelTestingRule.SwallowLast;

    /// <summary>Called by the Game dispatch after every NPC and town handler declined the packet.</summary>
    public static bool TrySwallowLast(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (!YieldsUnknown || packet.Length < 2 || session.AccountId <= 0 || session.CharacterId <= 0)
            return false;
        var opcode = BinaryPrimitives.ReadUInt16BigEndian(packet);
        if (Enum.IsDefined((GameOpcode)opcode) || !CityMarketServices.TryGetOpenPanel(session, world, out var task))
            return false;
        ConsoleLog.Warning($"Game[{session.ConnectionId}] Market panel task {task} sent unknown request 0x{opcode:X4} " +
            $"({packet.Length} bytes), left unanswered: {Convert.ToHexString(packet[..Math.Min(packet.Length, LoggedBytes)])}.");
        return true;
    }
}
