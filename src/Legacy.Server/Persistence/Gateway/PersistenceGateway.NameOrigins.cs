using Legacy.Server.Domain;

namespace Legacy.Server.Persistence.Gateway;

public sealed partial class PersistenceGateway
{
    internal Character? CreateAtOrigin(int accountId, CharacterAppearance appearance, int maximumCharacters)
    {
        var created = NameOrigins.Create(_inner, accountId, appearance, maximumCharacters);
        if (created is not null)
            Drop(created.Id);
        return created;
    }
}
