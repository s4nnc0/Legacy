using System.Net;
using System.Security.Cryptography;

namespace Legacy.Server.Battle;

public sealed record BattleAdmission(
    int AccountId,
    int CharacterId,
    int RoomId,
    long SourceConnectionId,
    long Generation);

public sealed class BattleHandoffRegistry
{
    private sealed record Lease(
        BattleAdmission Admission,
        byte[] Token,
        IPAddress ExpectedAddress,
        DateTimeOffset ExpiresAt);

    private readonly object _gate = new();
    private readonly Dictionary<int, Lease> _leases = [];
    private readonly Func<DateTimeOffset> _clock;

    public BattleHandoffRegistry(Func<DateTimeOffset>? clock = null)
        => _clock = clock ?? (() => DateTimeOffset.UtcNow);

    public bool TryArm(
        BattleAdmission admission,
        ReadOnlySpan<byte> token,
        IPAddress expectedAddress,
        TimeSpan lifetime)
    {
        ArgumentNullException.ThrowIfNull(admission);
        ArgumentNullException.ThrowIfNull(expectedAddress);
        if (admission.AccountId <= 0 || admission.CharacterId <= 0 ||
            admission.RoomId <= 0 || admission.SourceConnectionId <= 0 ||
            admission.Generation <= 0 || token.Length != Login.LoginTicketRegistry.TokenLength ||
            lifetime <= TimeSpan.Zero)
        {
            return false;
        }
        var lease = new Lease(
            admission,
            token.ToArray(),
            expectedAddress.MapToIPv6(),
            _clock().Add(lifetime));
        lock (_gate)
        {
            if (_leases.TryGetValue(admission.CharacterId, out var existing) &&
                existing.ExpiresAt > _clock())
            {
                return false;
            }
            _leases[admission.CharacterId] = lease;
            return true;
        }
    }

    public bool TryConsume(
        int characterId,
        ReadOnlySpan<byte> token,
        IPAddress remoteAddress,
        out BattleAdmission admission)
    {
        admission = default!;
        ArgumentNullException.ThrowIfNull(remoteAddress);
        if (characterId <= 0 || token.Length != Login.LoginTicketRegistry.TokenLength)
            return false;
        lock (_gate)
        {
            if (!_leases.TryGetValue(characterId, out var lease))
                return false;
            if (lease.ExpiresAt <= _clock())
            {
                _leases.Remove(characterId);
                return false;
            }
            if (!lease.ExpectedAddress.Equals(remoteAddress.MapToIPv6()) ||
                !CryptographicOperations.FixedTimeEquals(token, lease.Token))
            {
                return false;
            }
            _leases.Remove(characterId);
            admission = lease.Admission;
            return true;
        }
    }

    public bool TryRevoke(int characterId, long generation)
    {
        lock (_gate)
        {
            if (!_leases.TryGetValue(characterId, out var lease) ||
                lease.Admission.Generation != generation)
            {
                return false;
            }
            return _leases.Remove(characterId);
        }
    }
}
