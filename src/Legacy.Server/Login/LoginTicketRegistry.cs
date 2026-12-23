using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace Legacy.Server.Login;

public sealed record LoginTicket(
    int AccountId,
    int CharacterId,
    byte[] Token,
    DateTimeOffset ExpiresAt);

public sealed class LoginTicketRegistry
{
    private sealed record PendingLoginTicket(
        LoginTicket Ticket,
        Action? RetireLoginConnection);

    public const int TokenLength = 128;
    private readonly ConcurrentDictionary<int, PendingLoginTicket> _tickets = new();
    private readonly TimeSpan _lifetime;

    public LoginTicketRegistry(TimeSpan? lifetime = null)
    {
        _lifetime = lifetime ?? TimeSpan.FromMinutes(2);
        if (_lifetime <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(lifetime));
    }

    public LoginTicket Issue(
        int accountId,
        int characterId,
        Action? retireLoginConnection = null)
    {
        if (accountId <= 0 || characterId <= 0)
            throw new ArgumentOutOfRangeException(nameof(accountId));
        var ticket = new LoginTicket(
            accountId,
            characterId,
            RandomNumberGenerator.GetBytes(TokenLength),
            DateTimeOffset.UtcNow.Add(_lifetime));
        _tickets[characterId] = new PendingLoginTicket(ticket, retireLoginConnection);
        return ticket;
    }

    public bool Holds(int characterId, ReadOnlySpan<byte> token) =>
        token.Length == TokenLength &&
        _tickets.TryGetValue(characterId, out var pending) &&
        pending.Ticket is { } candidate &&
        candidate.ExpiresAt >= DateTimeOffset.UtcNow &&
        CryptographicOperations.FixedTimeEquals(token, candidate.Token);

    public bool TryRedeem(int characterId, ReadOnlySpan<byte> token, out LoginTicket ticket)
    {
        ticket = default!;
        if (token.Length != TokenLength ||
            !_tickets.TryGetValue(characterId, out var pending) ||
            pending.Ticket is not { } candidate ||
            candidate.ExpiresAt < DateTimeOffset.UtcNow ||
            !CryptographicOperations.FixedTimeEquals(token, candidate.Token))
        {
            return false;
        }
        if (!((ICollection<KeyValuePair<int, PendingLoginTicket>>)_tickets)
                .Remove(new KeyValuePair<int, PendingLoginTicket>(characterId, pending)))
        {
            return false;
        }
        ticket = candidate;
        pending.RetireLoginConnection?.Invoke();
        return true;
    }
}
