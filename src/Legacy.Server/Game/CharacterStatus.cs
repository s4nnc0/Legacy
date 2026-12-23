using System.Buffers.Binary;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Game;

/// <summary>
/// <see cref="CharacterStatusTestingRule"/>: the Status (rank) the client holds for the player, written into every packet that carries it,
/// so the client sees one value.
/// </summary>
public static class CharacterStatus
{
    public const int RoomStateOffset = 43;
    public const int IdentityNameOffset = 17;
    public const int IdentityNameBytes = 30;
    public const int IdentityAfterName = 11;
    public const int CharacterRecordOffset = 43;
    public const int WeaponPageOffset = 12;
    public const int TemperListOffset = 16;
    public const int BrokerSearchOffset = 20;

    /// <summary>The rule every Game answer is sent under.</summary>
    public static CharacterStatusTestingRule Rule { get; private set; } = CharacterStatusTestingRule.None;

    /// <summary>The test of the hooks: false under none.</summary>
    public static bool On => Rule != CharacterStatusTestingRule.None;

    public static void Use(CharacterStatusTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.characterStatus must be {CharacterStatusTestingRules.Allowed}; the configuration gives {rule:D}.");
        Rule = rule;
    }

    /// <summary>The Status a rule sends; 0 for none, which sends nothing new.</summary>
    public static byte StatusOf(CharacterStatusTestingRule rule) => rule switch
    {
        CharacterStatusTestingRule.PerimeterGeneral => 13,
        _ => 0,
    };

    /// <summary>The client's name of a Status.</summary>
    public static string NameOf(byte status) => status switch
    {
        0 => "Recruit",
        13 => "Perimeter General",
        _ => $"Status {status}",
    };

    /// <summary>The start line's text.</summary>
    public static string StartLine(CharacterStatusTestingRule rule) =>
        $"Character Status: {rule} (" + (rule == CharacterStatusTestingRule.None
            ? "every packet carries the Status it carried before: 03:01, the own 03:0F, 03:12 and Broker search 0 (Recruit), " +
              "the weapon pages 13 under the testing arsenal, else 3 or 4"
            : $"Status {StatusOf(rule)} ({NameOf(StatusOf(rule))}) in 03:01 wire 43, the own 03:0F wire 28+L, 03:12 wire 43, " +
              "0A0B 4/140/141/142/322 wire 12, 105/456/108 wire 16 and 128/129/130 wire 20, for every character at every login; " +
              "nothing is stored; the Forge, Chi and Grinding rows of every weapon level pass the client's Status gate") + ").";

    /// <summary>
    /// The wire offset of the byte the client takes as the player's Status (03:12: the rank Character Info shows) in
    /// <paramref name="packet"/>, or -1 when it carries none.
    /// </summary>
    public static int OffsetOf(ReadOnlySpan<byte> packet)
    {
        if (packet.Length < 10 || BinaryPrimitives.ReadInt32BigEndian(packet[6..]) < 0)
            return -1;
        int offset;
        switch ((GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(packet))
        {
            case GameOpcode.RoomState:
                offset = RoomStateOffset;
                break;
            case GameOpcode.EntityInfo:
            {
                if (packet.Length <= IdentityNameOffset || BinaryPrimitives.ReadInt32BigEndian(packet[10..]) != GameWireCodec.PlayerEntityId)
                    return -1;
                // Without a NUL in its first 30 bytes the name is 30 long; a packet that ends sooner is too short for the Status.
                var name = packet[IdentityNameOffset..];
                var length = name[..Math.Min(name.Length, IdentityNameBytes)].IndexOf((byte)0);
                offset = IdentityNameOffset + (length < 0 ? IdentityNameBytes : length) + IdentityAfterName;
                break;
            }
            case GameOpcode.CharacterPanel:
            case (GameOpcode)PlayerStatus.Opcode:
                // 0313, Status on another player: the same record, so the same byte.
                offset = CharacterRecordOffset;
                break;
            case GameOpcode.SceneTaskData:
                if (packet.Length < 12)
                    return -1;
                offset = BinaryPrimitives.ReadUInt16BigEndian(packet[10..]) switch
                {
                    4 or 140 or 141 or 142 or 322 => WeaponPageOffset,
                    105 or 456 or 108 => TemperListOffset,
                    128 or 129 or 130 => BrokerSearchOffset,
                    _ => -1,
                };
                break;
            default:
                return -1;
        }
        return offset >= 0 && offset < packet.Length ? offset : -1;
    }

    public static GameProtocolResult Apply(GameSessionContext session, GameProtocolResult response)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(response);
        var rule = Rule;
        if (rule == CharacterStatusTestingRule.None)
            return response;
        var status = StatusOf(rule);
        GameOutboundFrame[]? frames = null;
        List<string>? lines = null;
        for (var f = 0; f < response.Frames.Count; f++)
        {
            var frame = response.Frames[f];
            byte[][]? packets = null;
            for (var p = 0; p < frame.Packets.Count; p++)
            {
                var packet = frame.Packets[p];
                var offset = OffsetOf(packet);
                if (offset < 0 || packet[offset] == status)
                    continue;
                packets ??= [.. frame.Packets];
                var patched = packet.ToArray();
                patched[offset] = status;
                packets[p] = patched;
                var opcode = BinaryPrimitives.ReadUInt16BigEndian(packet);
                if (opcode is (ushort)GameOpcode.RoomState or (ushort)GameOpcode.CharacterPanel)
                    (lines ??= []).Add($"Game[{session.ConnectionId}] Character Status: 0x{opcode:X4} Status {packet[offset]} -> {status} " +
                        $"({NameOf(status)}) at wire {offset}.");
            }
            if (packets is null)
                continue;
            frames ??= [.. response.Frames];
            frames[f] = frame with { Packets = packets };
        }
        if (frames is null)
            return response;
        if (lines is not null)
            foreach (var line in lines)
                ConsoleLog.Info(line);
        return response with { Frames = frames };
    }
}
