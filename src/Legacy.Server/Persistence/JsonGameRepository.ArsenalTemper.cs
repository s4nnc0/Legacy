using Legacy.Server.Domain;

namespace Legacy.Server.Persistence;

public sealed partial class JsonGameRepository
{
    /// <summary>The arsenal record a service on <paramref name="weaponId"/> ends under Keep; null otherwise.</summary>
    private ArsenalCopyRecord? ServicedArsenalCopy(Character character, int weaponId) =>
        ArsenalTemperPolicy.Keeps && ArsenalCopyOf(character) is { } record && record.WeaponInstanceId == weaponId ? record : null;

    /// <summary>Drops <paramref name="record"/>; the caller restores <c>ArsenalCopies</c> when the save fails.</summary>
    private void EndArsenalCopy(ArsenalCopyRecord? record)
    {
        if (record is not null)
            _state.ArsenalCopies = _state.ArsenalCopies?.Where(item => !ReferenceEquals(item, record)).ToList();
    }
}
