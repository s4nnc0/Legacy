using Legacy.Server.Domain;
using Legacy.Server.Persistence.Gateway;
using Legacy.Server.Persistence.Postgres;

namespace Legacy.Server.Persistence;

/// <summary>The outcome of a save of the Communication Settings.</summary>
public enum CommunicationSettingsOutcome
{
    Applied,

    /// <summary>The stored settings are these already; nothing was written.</summary>
    Unchanged,

    /// <summary>The character is not stored (deleted, or another account's id).</summary>
    UnknownCharacter,

    /// <summary>The storage keeps no settings (neither the JSON nor the PostgreSQL storage, nor the persistence layer over one).</summary>
    Unsupported,
}

/// <summary>
/// The Communication Settings of a character (<see cref="CommunicationValues"/>), kept beside the character, not in it, as fields and never
/// as the client's raw block.
/// </summary>
internal static class CommunicationSettingsStore
{
    /// <summary>
    /// A failure every call of a storage raises while it is set (null: none, the server never sets it), as a storage that cannot be
    /// reached.
    /// </summary>
    internal static Exception? Fault { get; set; }

    internal static Action<string>? CallProbe { get; set; }

    /// <summary>The character's settings, checked; null when it saved none or the storage keeps none.</summary>
    public static CommunicationValues? Of(IGameRepository repository, FriendKey character)
    {
        if (repository is not PersistenceGateway) Enter(nameof(Of));
        return repository switch
        {
            PersistenceGateway gateway => gateway.CommunicationSettingsOf(character),
            JsonGameRepository json => json.CommunicationSettingsOf(character)?.Checked(),
            PostgresGameRepository postgres => postgres.CommunicationSettingsOf(character)?.Checked(),
            _ => null,
        };
    }

    /// <summary>
    /// Saves <paramref name="values"/> (checked) for the character in one save or transaction, unless they are the stored ones.
    /// </summary>
    public static CommunicationSettingsOutcome Save(IGameRepository repository, FriendKey character, CommunicationValues values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (character.AccountId <= 0 || character.CharacterId <= 0)
            throw new ArgumentException("The settings belong to a stored character.", nameof(character));
        values = values.Checked();
        if (repository is not PersistenceGateway) Enter(nameof(Save));
        return repository switch
        {
            PersistenceGateway gateway => gateway.SaveCommunicationSettings(character, values),
            JsonGameRepository json => json.SaveCommunicationSettings(character, values),
            PostgresGameRepository postgres => postgres.SaveCommunicationSettings(character, values),
            _ => CommunicationSettingsOutcome.Unsupported,
        };
    }

    private static void Enter(string call)
    {
        CallProbe?.Invoke(call);
        if (Fault is { } fault)
            throw fault;
    }
}
