using Legacy.Server.Battle;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game;

/// <summary>
/// The testing arsenal in the House Armory (0A0B / 0A03 task 140) and Main Commands → Weapons (0A0B task 4) of the characters
/// <see cref="WeaponArsenal"/> names.
/// </summary>
public static class TestingArsenal
{
    private static WeaponArsenal _arsenal = WeaponArsenal.None;

    public static WeaponArsenal Current => _arsenal;

    public static bool OwnedOnly { get; private set; }

    public static void UseOwnedOnly(bool enabled) => OwnedOnly = enabled;

    public static bool OwnedOnlyFor(Character character) => OwnedOnly && _arsenal.Applies(character);

    /// <summary>The arsenal of this server (set once at start; <see cref="WeaponArsenal.None"/> keeps retail behaviour).</summary>
    public static void Use(WeaponArsenal arsenal)
    {
        _arsenal = arsenal ?? throw new ArgumentNullException(nameof(arsenal));
        if (arsenal.IsOff)
            return;
        ConsoleLog.Info($"Testing arsenal for {string.Join(", ", arsenal.Names)}: {arsenal.Sample.Count} weapon(s), one per line " +
            $"({string.Join(", ", arsenal.Sample.Select(item => item.CatalogId))}); weapon lists carry Status {WeaponArsenal.Status}.");
    }

    /// <summary>The rows of an arsenal page: own copies (the equipped one first), then the arsenal weapons not yet listed.</summary>
    public static List<PreparationWeaponPage.Row> Rows(Character character, ClientWeaponCatalog weapons, out int dropped,
        int preferredInstanceId = 0)
    {
        var rows = new List<PreparationWeaponPage.Row>();
        var listed = new HashSet<ushort>();
        dropped = 0;
        var first = preferredInstanceId > 0 ? preferredInstanceId : character.EquippedWeaponInstanceId;
        foreach (var instance in character.Weapons.OrderBy(item => item.Id == first ? 0 : 1)
                     .ThenBy(item => item.Id))
        {
            if (!ParticipantLoadout.IsPlayerWeapon(instance.CatalogId) || !weapons.TryGet(instance.CatalogId, out var definition))
                continue;
            if (rows.Count == PreparationWeaponPage.MaximumRows)
            {
                dropped++;
                continue;
            }
            rows.Add(new PreparationWeaponPage.Row(instance, definition, false));
            listed.Add(instance.CatalogId);
        }
        // All stored copies remain on the page, including existing arsenal copies.
        if (OwnedOnlyFor(character))
            return rows;
        foreach (var definition in _arsenal.Sample)
        {
            if (!listed.Add(definition.CatalogId))
                continue;
            if (rows.Count == PreparationWeaponPage.MaximumRows)
                dropped++;
            else
                rows.Add(PreparationWeaponPage.Loan(definition));
        }
        return rows;
    }

    /// <summary>0A0B task 140 of an arsenal character: the page, and its tokens kept for the equip.</summary>
    public static bool TryArmoryRoster(GameSessionContext session, Character character, int sequence, byte interactionMode,
        int target, ClientWeaponCatalog weapons, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (!_arsenal.Applies(character) || weapons.IsEmpty)
            return false;
        var rows = Rows(character, weapons, out var dropped);
        var (packet, tokens) = PreparationWeaponPage.Build(sequence, rows, ArmoryWireCodec.TaskId, WeaponArsenal.Status);
        session.Armory.Set(character.Id, session.CurrentSceneKey, target, interactionMode,
            tokens.ToDictionary(item => item.Key, item => OwnedOnlyFor(character)
                ? item.Value.InstanceId : -(int)item.Value.CatalogId));
        ConsoleLog.Info($"Game[{session.ConnectionId}] returned the testing arsenal for Armory task 140, character {character.Id} " +
            $"({character.Name}): {rows.Count} row(s), {rows.Count(row => !row.Loan)} own, equipped {character.WeaponId}, " +
            $"Status {WeaponArsenal.Status}" + (dropped == 0 ? "." : $"; {dropped} over {PreparationWeaponPage.MaximumRows} left out."));
        result = GameProtocolResult.One(packet);
        return true;
    }

    /// <summary>
    /// 0A03 task 140 of an arsenal character whose token was issued by <see cref="TryArmoryRoster"/> (a negative catalog id).
    /// </summary>
    public static bool TryEquip(GameSessionContext session, Character character, int sequence, int issued,
        IGameRepository repository, ClientWeaponCatalog weapons, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (!_arsenal.Applies(character))
            return false;
        if (OwnedOnlyFor(character))
            return EquipStored(session, character, sequence, issued, repository, weapons, out result);
        if (issued >= 0)
            return false;
        var catalogId = (ushort)Math.Min(-(long)issued, ushort.MaxValue);
        var owned = character.Weapons.Any(item => item.CatalogId == catalogId);
        Character? equipped = null;
        var reason = "";
        if (!owned && !_arsenal.Lists(catalogId))
            reason = "not on the arsenal page";
        else if (!ParticipantLoadout.IsPlayerWeapon(catalogId) || !weapons.TryGet(catalogId, out var definition))
            reason = "not a player weapon";
        else if (repository is not ITestingArsenalRepository arsenal)
            reason = "the repository keeps no arsenal copies";
        else
        {
            try
            {
                equipped = arsenal.EquipArsenalWeapon(session.AccountId, character.Id, catalogId, definition.Rank);
                if (equipped is null)
                    reason = "no such character";
            }
            catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                reason = $"not saved ({exception.Message})";
            }
        }
        if (equipped is null)
        {
            ConsoleLog.Warning($"Game[{session.ConnectionId}] could not equip arsenal weapon {catalogId} for character " +
                $"{character.Id}: {reason}.");
            result = GameProtocolResult.One(ArmoryWireCodec.BuildActionFailure(sequence));
            return true;
        }
        ConsoleLog.Success($"Game[{session.ConnectionId}] equipped arsenal weapon {catalogId} for character {character.Id} " +
            $"({character.Name}): copy {equipped.EquippedWeaponInstanceId}, {equipped.Weapons.Count} weapon(s) owned.");
        result = GameProtocolResult.Aggregate(ArmoryWireCodec.BuildActionSuccess(sequence), ArmoryWireCodec.BuildAppearanceInvalidation());
        return true;
    }

    private static bool EquipStored(GameSessionContext session, Character character, int sequence, int instanceId,
        IGameRepository repository, ClientWeaponCatalog weapons, out GameProtocolResult result)
    {
        result = GameProtocolResult.One(ArmoryWireCodec.BuildActionFailure(sequence));
        if (instanceId <= 0 || character.Weapons.FirstOrDefault(item => item.Id == instanceId) is not { } copy ||
            !ParticipantLoadout.IsPlayerWeapon(copy.CatalogId) || !weapons.TryGet(copy.CatalogId, out _))
            return true;
        try
        {
            if (repository.EquipOwnedWeapon(session.AccountId, character.Id, instanceId) is null)
                return true;
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            ConsoleLog.Warning($"Game[{session.ConnectionId}] could not equip stored copy {instanceId}: {exception.Message}");
            return true;
        }
        ConsoleLog.Success($"Game[{session.ConnectionId}] equipped stored weapon {copy.CatalogId}, copy {instanceId}.");
        result = GameProtocolResult.Aggregate(ArmoryWireCodec.BuildActionSuccess(sequence), ArmoryWireCodec.BuildAppearanceInvalidation());
        return true;
    }

    /// <summary>0A0B task 4 outside Battle Preparations for an arsenal character: the page (view only, no tokens kept).</summary>
    public static bool TryWeaponsPage(GameSessionContext session, Character? character, int sequence, ClientWeaponCatalog weapons,
        out byte[] packet)
    {
        packet = [];
        if (character is null || !_arsenal.Applies(character) || weapons.IsEmpty)
            return false;
        var rows = Rows(character, weapons, out _);
        packet = PreparationWeaponPage.Build(sequence, rows, CityMainCommands.WeaponsTask, WeaponArsenal.Status).Packet;
        ConsoleLog.Info($"Game[{session.ConnectionId}] Main Commands: Weapons, the testing arsenal ({rows.Count} row(s), " +
            $"Status {WeaponArsenal.Status}).");
        return true;
    }
}
