using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game;

/// <summary>Test period: an unknown login name creates its account (<see cref="AccountTestingRule.AutoCreate"/>).</summary>
public static class TestPeriodAccounts
{
    private static AccountTestingRule _rule = AccountTestingRule.Manual;

    /// <summary>The rule of every login afterwards (set once at start).</summary>
    public static void Use(AccountTestingRule rule) => _rule = rule;

    public static AccountTestingRule Rule => _rule;

    /// <summary>
    /// The account a login that <see cref="IGameRepository.Authenticate"/> refused may still get: under AutoCreate, a new account when
    /// nobody uses the name.
    /// </summary>
    public static Account? CreateOnFirstLogin(IGameRepository repository, string username, string password)
    {
        ArgumentNullException.ThrowIfNull(repository);
        if (_rule != AccountTestingRule.AutoCreate || string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password))
            return null;
        if (Login.PasswordPolicy.Active && Login.PasswordPolicy.RefusesNewAccount(password, username)) return null;
        try
        {
            var account = repository.CreateAccount(username, password);
            ConsoleLog.Info($"Test period: account '{account.Username}' created at its first login (ID {account.Id}).");
            return account;
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException)
        {
            // The name exists (a wrong password) or is not a valid account name.
            return null;
        }
    }
}

/// <summary>Test period: a new character starts ready for Confront (<see cref="NewCharacterTestingRule.Ready"/>).</summary>
public static class NewCharacterSetup
{
    private static NewCharacterTestingRule _rule = NewCharacterTestingRule.Tutorial;

    /// <summary>The rule of every character created afterwards (set once at start).</summary>
    public static void Use(NewCharacterTestingRule rule) => _rule = rule;

    public static NewCharacterTestingRule Rule => _rule;

    /// <summary>The created character, under Ready with its First Battle completed and the starter weapon equipped.</summary>
    public static Character? Apply(IGameRepository repository, Character? created)
    {
        ArgumentNullException.ThrowIfNull(repository);
        if (ProgressionRules.Retail) created = NewCharacterFurniture.Apply(repository, created); else
        if (NewCharacterFurniture.Active) created = NewCharacterFurniture.Apply(repository, created);
        if (_rule != NewCharacterTestingRule.Ready || created is null)
            return created;
        repository.EnsureCharacterHasWeapon(created.AccountId, created.Id, CharacterDefaults.FirstBattleStarterWeaponCatalogId,
            CharacterDefaults.FirstBattleStarterWeaponCatalogRank);
        var ready = repository.MarkFirstBattleCompleted(created.AccountId, created.Id) ?? created;
        ConsoleLog.Info($"Test period: character '{ready.Name}' starts ready (First Battle completed, starter weapon " +
            $"{CharacterDefaults.FirstBattleStarterWeaponCatalogId} equipped).");
        return ready;
    }
}
