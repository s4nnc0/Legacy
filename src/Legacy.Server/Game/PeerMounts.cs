using System.Buffers.Binary;
using Legacy.Server.Configuration;
using Legacy.Server.World;

namespace Legacy.Server.Game;

/// <summary><see cref="PeerMountsTestingRule"/>: whether the others of a Generic scene see a player ride its animal.</summary>
public static class PeerMounts
{
    /// <summary>The mount answer and its length: opcode, rider, mount, field, pose, mode.</summary>
    public const ushort MountOpcode = 0x682E;
    public const int MountLength = 19;

    /// <summary>The modes of an accepted 033F: 1 mounts, 0 dismounts.</summary>
    public const byte Mounting = 1, Dismounting = 0;

    /// <summary>The 03:10 link bits of a remote body's second trailing byte: rider and animal.</summary>
    public const byte RiderLink = 0x20, AnimalLink = 0x40;

    private static volatile PeerMountsTestingRule _rule = PeerMountsTestingRule.Off;

    /// <summary>One accepted 033F as the rider's own 682E carried it.</summary>
    internal readonly record struct Mount(ushort Field, SceneSpawn Pose, byte Mode);

    public static PeerMountsTestingRule Rule => _rule;

    /// <summary>Linked is set; the hooks run only when another player's animal is shown as well (<see cref="Relayed"/>).</summary>
    public static bool Linked => _rule == PeerMountsTestingRule.Linked;

    /// <summary>The first test of every hook: linked, and the others hold the animal (peerCompanions shown).</summary>
    public static bool Relayed => Linked && PeerCompanions.Shown;

    /// <summary>The rule of every mount and record afterwards; a number outside the enum is refused and the rule stays.</summary>
    public static void Use(PeerMountsTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.peerMounts must be off or linked; the configuration gives {rule:D}.");
        _rule = rule;
    }

    /// <summary>The start line's text.</summary>
    public static string StartLine() =>
        $"Peer mounts: {_rule} (" + (Linked
            ? "with peerCompanions shown, a player's accepted 033F reaches the others of its Generic scene as its own 682E with its " +
              "body id and its animal's 0x04000000 | id (mode 1 mounts, 0 dismounts); while it rides, the 03:10 of its body " +
              "carries 0x20 and the 03:10 of its animal 0x40 at the rider's pose, so a player who arrives later sees it mounted " +
              "; its departure is the one 6810 of both; under peerCompanions off the others hold no animal and " +
              "nothing is sent"
            : "the others are not told of a mount: no 682E, 03:10 without link bits") + ").";

    /// <summary>The 682E of the rider's own answer to an accepted 033F: rider 0x100, its animal 0x04000100, mode 1 or 0.</summary>
    internal static bool TryAccepted(GameProtocolResult response, out Mount mount)
    {
        ArgumentNullException.ThrowIfNull(response);
        mount = default;
        foreach (var frame in response.Frames)
        {
            foreach (var packet in frame.Packets)
            {
                if (packet.Length != MountLength || BinaryPrimitives.ReadUInt16BigEndian(packet) != MountOpcode ||
                    BinaryPrimitives.ReadInt32BigEndian(packet.AsSpan(2)) != GameWireCodec.PlayerEntityId ||
                    BinaryPrimitives.ReadInt32BigEndian(packet.AsSpan(6)) != LieutenantHouse.CompanionEntityId ||
                    packet[18] is not (Mounting or Dismounting))
                    continue;
                mount = new Mount(BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(10)),
                    new SceneSpawn(BinaryPrimitives.ReadInt16BigEndian(packet.AsSpan(12)), BinaryPrimitives.ReadInt16BigEndian(packet.AsSpan(14)),
                        packet[16], packet[17]), packet[18]);
                return true;
            }
        }
        return false;
    }

    /// <summary>682E for the others: the rider's own with its body id and its animal's id (0x04000000 | that id).</summary>
    internal static byte[] Relay(int entityId, Mount mount)
    {
        if (entityId is < ScenePresence.FirstEntityId or > ScenePresence.LastEntityId)
            throw new ArgumentOutOfRangeException(nameof(entityId));
        if (mount.Mode is not (Mounting or Dismounting))
            throw new ArgumentOutOfRangeException(nameof(mount));
        return GameWireCodec.BuildMount(entityId, PeerCompanions.IdFor(entityId), mount.Field, mount.Pose, mount.Mode);
    }

    internal static byte[] Link(byte[] position, byte bit)
    {
        ArgumentNullException.ThrowIfNull(position);
        if (bit is not (RiderLink or AnimalLink))
            throw new ArgumentOutOfRangeException(nameof(bit));
        if (position.Length != 22 || BinaryPrimitives.ReadUInt16BigEndian(position) != (ushort)GameOpcode.EntityPosition)
            throw new ArgumentException("A 03:10 answer of 22 bytes.", nameof(position));
        position[^2] = 0;
        position[^1] = bit;
        return position;
    }

    /// <summary>The log note of a relayed mount.</summary>
    internal static string Note(int entityId, Mount mount, int sceneKey) =>
        $"peer {entityId:X} {(mount.Mode == Mounting ? "mounted" : "dismounted")} its companion 0x{PeerCompanions.IdFor(entityId):X8} in 0x{sceneKey:X8}";
}
