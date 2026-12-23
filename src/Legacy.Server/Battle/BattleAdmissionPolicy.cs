using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

/// <summary>The Battle probe 00:01 under <see cref="BattleAdmissionTestingRule"/>.</summary>
public static class BattleAdmissionPolicy
{
    private static BattleAdmissionTestingRule _rule = BattleAdmissionTestingRule.Storage;

    public static BattleAdmissionTestingRule Rule => _rule;

    /// <summary>The first test of the probe's hook: false under storage.</summary>
    public static bool Lease => _rule == BattleAdmissionTestingRule.Lease;

    public static void Use(BattleAdmissionTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.battleAdmission must be storage or lease; the configuration gives {rule:D}.");
        _rule = rule;
    }

    /// <summary>The probe's checks without the storage.</summary>
    public static bool TryAdmit(
        BattleHandoffRegistry handoffs,
        Game.GameConnectionRegistry gameConnections,
        BattleSessionContext session,
        int characterId,
        ReadOnlySpan<byte> token,
        int sequence)
    {
        return handoffs.TryConsume(characterId, token, session.RemoteAddress, out var leased) &&
            leased.CharacterId == characterId &&
            gameConnections.IsCurrent(leased) &&
            session.TryAuthenticate(leased, token, sequence);
    }
}
