using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using Legacy.Server.Diagnostics;
using Legacy.Server.Login;
using Legacy.Server.Protocol;
using Legacy.Server.World;

namespace Legacy.Server.Game;

/// <summary>The Game server move behind the Peach Nymph's Teleport.</summary>
public static class CityTeleport
{
    public static readonly TimeSpan LeaseLifetime = TimeSpan.FromMinutes(1);

    private sealed record Lease(int Account, int Character, byte[] Token, IPAddress Address, WorldSnapshot World, int SceneKey,
        SceneSpawn Spawn, DateTimeOffset ExpiresAt, bool Mounted);

    private static readonly object Gate = new();
    private static readonly Dictionary<int, Lease> Leases = [];
    private static (IPAddress Address, ushort Port)? _endpoint;

    public static Func<DateTimeOffset> Clock { get; set; } = () => DateTimeOffset.UtcNow;

    /// <summary>The Game address and port the Login server list hands out.</summary>
    public static void Advertise(IPAddress address, ushort port)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork || port == 0)
            throw new ArgumentOutOfRangeException(nameof(address));
        lock (Gate) _endpoint = (address, port);
    }

    public static bool TryArm(GameSessionContext session, WorldSnapshot world, Scene scene, SceneSpawn spawn, out byte[] reply, int sequence)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(scene);
        reply = [];
        lock (Gate)
        {
            if (_endpoint is not { } endpoint || session.AccountId <= 0 || session.CharacterId <= 0 ||
                session.LoginToken.Length != LoginTicketRegistry.TokenLength)
                return false;
            Leases[session.CharacterId] = new Lease(session.AccountId, session.CharacterId, session.LoginToken.ToArray(),
                session.RemoteAddress.MapToIPv6(), world, scene.Key, spawn, Clock().Add(LeaseLifetime), session.Mounted);
            reply = BuildReconnect(sequence, endpoint.Address, endpoint.Port);
            return true;
        }
    }

    public static bool Holds(GameSessionContext session, int characterId, ReadOnlySpan<byte> token)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (session.AccountId != 0 || token.Length != LoginTicketRegistry.TokenLength)
            return false;
        var address = session.RemoteAddress.MapToIPv6();
        lock (Gate)
            return Leases.TryGetValue(characterId, out var lease) && lease.ExpiresAt > Clock() &&
                lease.Address.Equals(address) && CryptographicOperations.FixedTimeEquals(token, lease.Token);
    }

    /// <summary>01 from the reconnecting client: sequence, character id, u16 token length, token.</summary>
    public static bool TryLogin(GameSessionContext session, ReadOnlySpan<byte> packet, out GameProtocolResult result)
    {
        ArgumentNullException.ThrowIfNull(session);
        result = GameProtocolResult.None;
        if (packet.Length != 12 + LoginTicketRegistry.TokenLength || session.AccountId != 0 ||
            (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(packet) != GameOpcode.Login ||
            BinaryPrimitives.ReadUInt16BigEndian(packet[10..]) != LoginTicketRegistry.TokenLength)
            return false;
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        var characterId = BinaryPrimitives.ReadInt32BigEndian(packet[6..]);
        var token = packet[12..];
        Lease? lease;
        lock (Gate)
        {
            if (!Leases.TryGetValue(characterId, out lease))
                return false;
            if (lease.ExpiresAt <= Clock())
            {
                Leases.Remove(characterId);
                return false;
            }
            if (!lease.Address.Equals(session.RemoteAddress.MapToIPv6()) || !CryptographicOperations.FixedTimeEquals(token, lease.Token))
                return false;
            Leases.Remove(characterId);
        }
        if (BanEnforcement.Active && BanEnforcement.RefusesTeleport(session.ConnectionId, characterId, lease.Account)) return false;
        if (!lease.World.TryGetScene(lease.SceneKey, out var scene))
            return false;
        session.AccountId = lease.Account;
        session.CharacterId = lease.Character;
        session.LoginToken = token.ToArray();
        session.Lieutenants.Reset();
        session.Riding.Reset();
        CompanionAssignmentStore.Restore(session);
        session.RemountOnSync = lease.Mounted;
        session.MountForbidden = false;
        var camp = (byte)((scene.Key >> 8) & 255);
        session.VisitCamp = camp is >= 1 and <= 3 ? camp : (byte)0;
        session.ClickMenuOpen = false;
        session.FirstBattle.Reset();
        session.FirstBattleResults.Reset();
        session.CurrentSceneKey = scene.Key;
        session.PendingSceneKey = 0;
        session.PendingSpawn = null;
        session.Spawn = lease.Spawn;
        session.LastPosition = lease.Spawn;
        session.StartedClientScripts.Clear();
        session.OutstandingClientScript = null;
        session.Wardrobe.Clear();
        session.Armory.Clear();
        session.FurnitureStorage.Clear();
        session.GardenShed.Clear();
        ConsoleLog.Success($"Game[{session.ConnectionId}] character {characterId} for account {lease.Account} arrived by Teleport in " +
            $"{scene.Id} ({lease.Spawn.X}, {lease.Spawn.Z}).");
        result = GameProtocolResult.One(GameWireCodec.BuildLogin(sequence, true));
        return true;
    }

    /// <summary>01:01 heartbeat on the reconnecting connection before its 01.</summary>
    public static bool TryHeartbeat(GameSessionContext session, ReadOnlySpan<byte> packet, out GameProtocolResult result)
    {
        ArgumentNullException.ThrowIfNull(session);
        result = GameProtocolResult.None;
        if (packet.Length != 6 || session.AccountId != 0 ||
            (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(packet) != GameOpcode.Heartbeat)
            return false;
        var address = session.RemoteAddress.MapToIPv6();
        lock (Gate)
        {
            var now = Clock();
            if (!Leases.Values.Any(lease => lease.ExpiresAt > now && lease.Address.Equals(address)))
                return false;
        }
        ConsoleLog.Info($"Game[{session.ConnectionId}] heartbeat ahead of the Teleport login answered.");
        result = GameProtocolResult.One(GameWireCodec.BuildHeartbeat(BinaryPrimitives.ReadInt32BigEndian(packet[2..])));
        return true;
    }

    /// <summary>0A03 401 with result 1: u8 0, the four address bytes and the port big-endian.</summary>
    public static byte[] BuildReconnect(int sequence, IPAddress address, ushort port)
    {
        ArgumentNullException.ThrowIfNull(address);
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, GameOpcode.SceneTaskAction);
        writer.WriteInt32(sequence);
        writer.WriteInt32(1);
        writer.WriteUInt16(CityPeachNymph.Teleport);
        writer.WriteByte(0);
        writer.WriteBytes(address.GetAddressBytes());
        writer.WriteUInt16(port);
        return writer.ToArray();
    }
}
