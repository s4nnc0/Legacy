using System.Buffers.Binary;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Game;

/// <summary>The selection menu on another player's body: the client's second click on a selected body sends 0A0F.</summary>
public static class PlayerMenu
{
    /// <summary>The selection menu request: opcode, sequence, u32 body.</summary>
    public const ushort Request = 0x0A0F;

    /// <summary>The rows of the menu on a player (the client's command ids).</summary>
    public const ushort StatusRow = 53, WhisperRow = 54, PartyInviteRow = 55, BefriendRow = 56, BlockRow = 57, GuildInviteRow = 253;

    /// <summary>A 0A0F on another player's body, ahead of the town handlers; false leaves it to them (0A11 task -1).</summary>
    public static bool TryProcess(GameSessionContext session, ReadOnlySpan<byte> packet, out GameProtocolResult result)
    {
        ArgumentNullException.ThrowIfNull(session);
        result = GameProtocolResult.None;
        SocialPresence.HookProbe?.Invoke("PlayerMenu.TryProcess", session.ConnectionId);
        if (!(Friends.On || Party.On) || packet.Length != 10 || session.AccountId <= 0 || session.CharacterId <= 0 ||
            BinaryPrimitives.ReadUInt16BigEndian(packet) != Request)
            return false;
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        var body = BinaryPrimitives.ReadInt32BigEndian(packet[6..]);
        if (ScenePresence.PeerInScene(session, body, out _, out _) is not { } peer)
            return false;
        var rows = Rows();
        result = GameProtocolResult.One(ClickMenu.Build(sequence, rows));
        ConsoleLog.Info($"friends: Game[{session.ConnectionId}] menu on Game[{peer.ConnectionId}] ({string.Join(", ", rows)}).");
        return true;
    }

    /// <summary>The rows of the switches that are on, in the registry's order.</summary>
    public static IReadOnlyList<ushort> Rows()
    {
        var rows = new List<ushort>(6) { WhisperRow };
        // testing.playerStatus retail: Status leads the menu.
        if (PlayerStatus.On) rows.Insert(0, StatusRow);
        if (Party.Invites)
            rows.Add(PartyInviteRow);
        if (Friends.On)
            rows.Add(BefriendRow);
        if (Friends.Blocks)
            rows.Add(BlockRow);
        // testing.guild retail: Invite to Guild (0C0F) for everyone; a character that may not invite is told so.
        if (Guild.On)
            rows.Add(GuildInviteRow);
        return rows;
    }
}
