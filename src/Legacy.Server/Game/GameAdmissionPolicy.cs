using Legacy.Server.Battle;
using Legacy.Server.Configuration;
using Legacy.Server.Login;

namespace Legacy.Server.Game;

/// <summary>The Game login 00:01 under <see cref="GameAdmissionTestingRule"/>.</summary>
public static class GameAdmissionPolicy
{
    private static GameAdmissionTestingRule _rule = GameAdmissionTestingRule.Storage;

    public static GameAdmissionTestingRule Rule => _rule;

    /// <summary>The first test of the login's hook: false under storage.</summary>
    public static bool Lease => _rule == GameAdmissionTestingRule.Lease;

    public static void Use(GameAdmissionTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.gameAdmission must be storage or lease; the configuration gives {rule:D}.");
        _rule = rule;
    }

    /// <summary>The login's checks without the storage, in the same order.</summary>
    public static void Admit(
        LoginTicketRegistry tickets,
        GameReturnRegistry returns,
        GameSessionContext session,
        int characterId,
        ReadOnlySpan<byte> token,
        ref bool accepted,
        ref int accountId,
        ref GameReturnAdmission? gameReturn)
    {
        if (tickets.TryRedeem(characterId, token, out var ticket) && ticket.CharacterId == characterId)
        {
            accepted = true;
            accountId = ticket.AccountId;
        }
        else if (returns.TryConsume(characterId, token, session.RemoteAddress, out var leased))
        {
            accepted = true;
            accountId = leased.AccountId;
            gameReturn = leased;
        }
    }
}
