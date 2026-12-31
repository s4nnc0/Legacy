using System.Buffers.Binary;
using System.Text;
using Legacy.Server.Runtime;

namespace Legacy.Server.Game;

/// <summary>A leading ! followed by a letter is a private player-command prefix, even for typos or unsupported modes/channels.</summary>
internal static class PrivateChatCommands
{
    private const string Unknown = "!";
    private static readonly string[] Reserved = ["!gearset", "!emblem", "!endarena", "!npcpos", "!fightlubu", "!stoplubu", "!lubustop", "!resetlubu"];

    internal static string? Identify(ReadOnlySpan<byte> text)
    {
        var end = text.IndexOf((byte)0);
        if (end >= 0) text = text[..end];
        // Don't decode ordinary chat with no command marker.
        if (text.IndexOf((byte)'!') < 0)
            return null;
        var message = Encoding.UTF8.GetString(text).Trim();
        foreach (var command in Reserved)
        {
            if (message.StartsWith(command, StringComparison.OrdinalIgnoreCase) &&
                (message.Length == command.Length || char.IsWhiteSpace(message[command.Length])))
                return command;
        }
        // Unknown/typo commands are private, too.
        return message.Length > 1 && message[0] == '!' && char.IsAsciiLetter(message[1]) ? Unknown : null;
    }

    /// <summary>Catch reserved text left unhandled by the command router, before the town, room, tell and party chat relays.</summary>
    internal static bool TrySuppress(GameSessionContext session, ReadOnlySpan<byte> packet, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (session.AccountId <= 0 || session.CharacterId <= 0 || packet.Length < 7)
            return false;

        var opcode = BinaryPrimitives.ReadUInt16BigEndian(packet);
        var text = packet[6..];
        switch (opcode)
        {
            case TownChat.SayRequest:
            case TownChat.ShoutRequest:
            case RoomChat.SayRequest:
            case RoomChat.ShoutRequest:
            case RoomChat.TradeRequest:
            case RoomChat.ForceRequest:
            case PartyChat.TownRequest:
            case PartyChat.RoomRequest:
                break;
            case TownChat.TellRequest:
            case RoomChat.TellRequest:
                // Tells carry a recipient name and origin before the actual message.
                var nameEnd = text.IndexOf((byte)0);
                if (nameEnd <= 0 || text.Length - nameEnd - 1 < 3)
                    return false;
                text = text[(nameEnd + 3)..];
                break;
            default:
                return false;
        }
        if (text.IsEmpty || text[^1] != 0 || text[..^1].IndexOf((byte)0) >= 0)
            return false;
        var command = Identify(text);
        if (command is null)
            return false;

        var notice = command switch
        {
            "!npcpos" => (opcode is TownChat.SayRequest or TownChat.ShoutRequest) &&
                TownChat.IsPublicTown(session.CurrentSceneKey) && session.PendingSceneKey == 0
                ? TownOfficerPlacements.DescribePosition(session)
                : "Use !npcpos in town Say or Shout to read your position.",
            "!gearset" => GearSets.Enabled
                ? "Use !gearset in Say or Shout in town, your house or PvP Battle Preparations."
                : "Gear sets are not enabled.",
            "!endarena" => "Use !endarena in Arena battle Say chat.",
            "!emblem" => "Use !emblem in solo Arena battle Say chat.",
            _ => "Unknown command.",
        };
        result = GameProtocolResult.One(GameControl.BuildNotice(notice));
        return true;
    }

    internal static string BattleRefusal(string command) => command switch
    {
        "!npcpos" => "Use !npcpos in town Say or Shout to read your position.",
        "!gearset" => "Gear sets can only be changed before battle.",
        "!endarena" => "Use !endarena in Arena battle Say chat.",
        "!emblem" => "Use !emblem in solo Arena battle Say chat.",
        _ => "Unknown command.",
    };
}
