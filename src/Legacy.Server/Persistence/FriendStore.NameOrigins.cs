using Legacy.Server.Game;
using Legacy.Server.Persistence.Gateway;

namespace Legacy.Server.Persistence;

/// <summary>The lookup of 040F under testing.sameName retail.</summary>
internal static partial class FriendStore
{
    /// <summary>
    /// The stored character a request's name and origin name (<see cref="NameOrigin.Resolve"/>): one of several characters of the name by
    /// the origin, or by the text after the last '.'.
    /// </summary>
    public static NamedCharacter? Named(IGameRepository repository, string name, ushort origin)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (repository is not PersistenceGateway) Enter(nameof(Named));
        return NameOrigin.Resolve(key => NameOrigins.Holders(repository, key), name, origin, mayBeCut: true, out _) is { } holder
            ? new NamedCharacter(holder.AccountId, holder.CharacterId, holder.Name, holder.Origin)
            : null;
    }
}
