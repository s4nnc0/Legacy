using System.Text;
using System.Text.Json;
using Legacy.Server.Domain;
using Legacy.Server.Security;

namespace Legacy.Server.Persistence;

public sealed partial class JsonGameRepository : IGameRepository
{
    private const int CurrentWeaponCatalogRevision = 1;
    private const int CurrentWeaponInventoryRevision = 1;
    private const ushort FormerStarterWeaponCatalogId = 49;

    private sealed partial class State
    {
        public int WeaponCatalogRevision { get; set; }
        public int WeaponInventoryRevision { get; set; }
        public int NextAccountId { get; set; } = 1;
        public int NextCharacterId { get; set; } = 1;
        public int NextWeaponInstanceId { get; set; } = 1;
        public List<Account> Accounts { get; set; } = [];
        public List<Character> Characters { get; set; } = [];
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly object _gate = new();
    private readonly string _path;
    private State _state;

    public JsonGameRepository(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = Path.GetFullPath(path);
        var repositoryExists = File.Exists(_path);
        _state = Load(_path);
        var weaponCatalogMigrated = MigrateWeaponCatalog(_state);
        var weaponInventoryMigrated = MigrateWeaponInventory(_state);
        NormalizeCounters(_state);
        var weaponInventoryNormalized = NormalizeWeaponInventory(_state);
        var houseFurnitureNormalized = NormalizeHouseFurniture(_state);
        if (repositoryExists &&
            (weaponCatalogMigrated || weaponInventoryMigrated || weaponInventoryNormalized ||
             houseFurnitureNormalized))
        {
            Save();
        }
    }

    public Account? Authenticate(string username, string password)
    {
        lock (_gate)
        {
            var account = _state.Accounts.FirstOrDefault(candidate =>
                string.Equals(candidate.Username, username, StringComparison.OrdinalIgnoreCase));
            return account is not null && PasswordHasher.Verify(password, account.Password)
                ? account
                : null;
        }
    }

    public Account CreateAccount(string username, string password)
    {
        ValidateUsername(username);
        ArgumentException.ThrowIfNullOrWhiteSpace(password);
        lock (_gate)
        {
            if (_state.Accounts.Any(candidate =>
                    string.Equals(candidate.Username, username, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException("That account name already exists.");
            }

            var account = new Account(
                _state.NextAccountId++,
                username,
                PasswordHasher.Create(password),
                false,
                DateTimeOffset.UtcNow);
            _state.Accounts.Add(account);
            Save();
            return account;
        }
    }

    public bool SetEulaAccepted(int accountId)
    {
        lock (_gate)
        {
            var index = _state.Accounts.FindIndex(account => account.Id == accountId);
            if (index < 0)
                return false;
            if (_state.Accounts[index].EulaAccepted)
                return true;
            _state.Accounts[index] = _state.Accounts[index] with { EulaAccepted = true };
            Save();
            return true;
        }
    }

    public IReadOnlyList<Character> GetCharacters(int accountId)
    {
        lock (_gate)
        {
            return _state.Characters
                .Where(character => character.AccountId == accountId)
                .OrderBy(character => character.Id)
                .Select(SnapshotCharacter)
                .ToArray();
        }
    }

    public Character? GetCharacter(int accountId, int characterId)
    {
        lock (_gate)
        {
            var character = _state.Characters.FirstOrDefault(character =>
                character.AccountId == accountId && character.Id == characterId);
            return character is null ? null : SnapshotCharacter(character);
        }
    }

    public bool IsCharacterOwnedBy(int accountId, int characterId)
    {
        lock (_gate)
            return _state.Characters.Any(character =>
                character.AccountId == accountId && character.Id == characterId);
    }

    public Character? EnsureCharacterHasWeapon(
        int accountId,
        int characterId,
        ushort weaponCatalogId,
        byte catalogRank)
    {
        if (weaponCatalogId == 0)
            throw new ArgumentOutOfRangeException(nameof(weaponCatalogId));
        _ = WeaponInstance.GetBaseMaximumTemperCapacity(catalogRank);
        lock (_gate)
        {
            var index = _state.Characters.FindIndex(character =>
                character.AccountId == accountId && character.Id == characterId);
            if (index < 0)
                return null;
            var character = _state.Characters[index];
            var existingWeapon = character.Weapons.FirstOrDefault(
                weapon => weapon.CatalogId == weaponCatalogId);
            if (existingWeapon is not null)
            {
                if (character.EquippedWeaponInstanceId != 0)
                    return SnapshotCharacter(character);

                character = NormalizeCharacterWeaponInventory(character with
                {
                    EquippedWeaponInstanceId = existingWeapon.Id,
                    SavedAt = CurrentUnixTimeSeconds()
                });
                _state.Characters[index] = character;
                Save();
                return SnapshotCharacter(character);
            }

            var weapon = WeaponInstance.CreateFresh(
                AllocateWeaponInstanceId(_state),
                weaponCatalogId,
                catalogRank);
            // testing.progression retail: a Bronze Spear given here is the Instructor's (Game.Scenario.RetailStarterSpear), with the same
            // instance id.
            if (Legacy.Server.Configuration.ProgressionRules.Retail && weaponCatalogId == Legacy.Server.Game.Scenario.RetailStarterSpear.CatalogId) weapon = Legacy.Server.Game.Scenario.RetailStarterSpear.Create(weapon.Id);
            var weapons = character.Weapons
                .Append(weapon)
                .OrderBy(candidate => candidate.Id)
                .ToArray();
            character = NormalizeCharacterWeaponInventory(character with
            {
                Weapons = Array.AsReadOnly(weapons),
                EquippedWeaponInstanceId = character.EquippedWeaponInstanceId == 0
                    ? weapon.Id
                    : character.EquippedWeaponInstanceId,
                SavedAt = CurrentUnixTimeSeconds()
            });
            _state.Characters[index] = character;
            Save();
            return SnapshotCharacter(character);
        }
    }

    public Character? EquipOwnedWeapon(
        int accountId,
        int characterId,
        int weaponInstanceId)
    {
        if (weaponInstanceId <= 0)
            return null;
        lock (_gate)
        {
            var index = _state.Characters.FindIndex(character =>
                character.AccountId == accountId && character.Id == characterId);
            if (index < 0)
                return null;
            var character = _state.Characters[index];
            var weapon = character.Weapons.FirstOrDefault(
                candidate => candidate.Id == weaponInstanceId);
            if (weapon is null)
                return null;
            if (character.EquippedWeaponInstanceId == weaponInstanceId)
                return SnapshotCharacter(character);

            character = NormalizeCharacterWeaponInventory(character with
            {
                EquippedWeaponInstanceId = weapon.Id,
                SavedAt = CurrentUnixTimeSeconds()
            });
            _state.Characters[index] = character;
            Save();
            return SnapshotCharacter(character);
        }
    }

    public Character? UpdateCharacterEquipment(
        int accountId,
        int characterId,
        IReadOnlyList<ushort> equipmentIds)
    {
        ArgumentNullException.ThrowIfNull(equipmentIds);
        if (equipmentIds.Count != 5)
            throw new ArgumentException("Five equipment IDs are required.", nameof(equipmentIds));
        lock (_gate)
        {
            var index = _state.Characters.FindIndex(character =>
                character.AccountId == accountId && character.Id == characterId);
            if (index < 0)
                return null;
            var character = _state.Characters[index] with
            {
                HeadEquipmentId = equipmentIds[0],
                TorsoEquipmentId = equipmentIds[1],
                ArmsEquipmentId = equipmentIds[2],
                LegsEquipmentId = equipmentIds[3],
                CapeEquipmentId = equipmentIds[4],
                SavedAt = checked((int)DateTimeOffset.UtcNow.ToUnixTimeSeconds())
            };
            _state.Characters[index] = character;
            Save();
            return SnapshotCharacter(character);
        }
    }

    public Character? MarkFirstBattleCompleted(int accountId, int characterId)
    {
        lock (_gate)
        {
            var index = _state.Characters.FindIndex(character =>
                character.AccountId == accountId && character.Id == characterId);
            if (index < 0)
                return null;
            var character = _state.Characters[index];
            if (character.FirstBattleCompleted)
                return SnapshotCharacter(character);
            character = character with { FirstBattleCompleted = true };
            _state.Characters[index] = character;
            Save();
            return SnapshotCharacter(character);
        }
    }

    public Character? UpdateHouseFurniture(
        int accountId,
        int characterId,
        IReadOnlyList<HouseFurnitureItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var snapshot = SnapshotHouseFurniture(items);
        lock (_gate)
        {
            var index = _state.Characters.FindIndex(character =>
                character.AccountId == accountId && character.Id == characterId);
            if (index < 0)
                return null;
            var character = _state.Characters[index] with
            {
                HouseFurniture = Array.AsReadOnly(snapshot),
                SavedAt = CurrentUnixTimeSeconds()
            };
            var previous = _state.Characters[index];
            _state.Characters[index] = character;
            try
            {
                Save();
            }
            catch
            {
                _state.Characters[index] = previous;
                throw;
            }
            return SnapshotCharacter(character);
        }
    }

    public bool IsCharacterNameAvailable(string name)
    {
        if (!IsValidCharacterName(name))
            return false;
        lock (_gate)
        {
            return !_state.Characters.Any(character =>
                string.Equals(character.Name, name, StringComparison.OrdinalIgnoreCase));
        }
    }

    public Character? CreateCharacter(
        int accountId,
        CharacterAppearance appearance,
        int maximumCharacters) => CreateCharacter(accountId, appearance, maximumCharacters, atOrigin: false);

    private Character? CreateCharacter(int accountId, CharacterAppearance appearance, int maximumCharacters, bool atOrigin)
    {
        ArgumentNullException.ThrowIfNull(appearance);
        if (maximumCharacters <= 0)
            throw new ArgumentOutOfRangeException(nameof(maximumCharacters));
        lock (_gate)
        {
            if (!_state.Accounts.Any(account => account.Id == accountId) ||
                _state.Characters.Count(character => character.AccountId == accountId) >= maximumCharacters ||
                !IsValidCharacterName(appearance.Name) ||
                _state.Characters.Any(character =>
                    string.Equals(character.Name, appearance.Name, StringComparison.OrdinalIgnoreCase) &&
                    !(atOrigin && AtAnotherOrigin(character, appearance))))
            {
                return null;
            }

            var character = new Character(
                _state.NextCharacterId++,
                accountId,
                appearance.Name,
                appearance.Origin,
                appearance.Gender,
                appearance.BodyType,
                appearance.Face,
                appearance.Hairstyle,
                appearance.Personality,
                appearance.SkinColor,
                appearance.HairColor,
                appearance.EyeColor,
                0, 0, 0, 0, 0, 0,
                1,
                checked((int)DateTimeOffset.UtcNow.ToUnixTimeSeconds()),
                DateTimeOffset.UtcNow)
            {
                Force = appearance.Force
            };
            _state.Characters.Add(character);
            Save();
            return SnapshotCharacter(character);
        }
    }

    public bool DeleteCharacter(int accountId, int characterId)
    {
        lock (_gate)
        {
            var removed = _state.Characters.RemoveAll(character =>
                character.AccountId == accountId && character.Id == characterId) == 1;
            // The character's Communication Settings and friend list shares go in the same save; without any nothing changes.
            if (removed) DropCommunication(characterId);
            if (removed)
                Save();
            return removed;
        }
    }

    private static State Load(string path)
    {
        if (!File.Exists(path))
        {
            return new State
            {
                WeaponCatalogRevision = CurrentWeaponCatalogRevision,
                WeaponInventoryRevision = CurrentWeaponInventoryRevision
            };
        }
        var json = File.ReadAllText(path);
        return JsonSerializer.Deserialize<State>(json, JsonOptions)
            ?? throw new InvalidDataException("The JSON repository is empty.");
    }

    private void Save()
    {
        var directory = Path.GetDirectoryName(_path)
            ?? throw new InvalidOperationException("Storage path has no parent directory.");
        Directory.CreateDirectory(directory);
        var temporaryPath = _path + ".new";
        var json = JsonSerializer.Serialize(_state, JsonOptions);
        File.WriteAllText(temporaryPath, json, new UTF8Encoding(false));
        File.Move(temporaryPath, _path, true);
        SavesHook++;
    }

    private static void NormalizeCounters(State state)
    {
        state.NextAccountId = Math.Max(
            state.NextAccountId,
            state.Accounts.Select(account => account.Id).DefaultIfEmpty().Max() + 1);
        state.NextCharacterId = Math.Max(
            state.NextCharacterId,
            state.Characters.Select(character => character.Id).DefaultIfEmpty().Max() + 1);
    }

    private static bool MigrateWeaponCatalog(State state)
    {
        if (state.WeaponCatalogRevision < 0 ||
            state.WeaponCatalogRevision > CurrentWeaponCatalogRevision)
        {
            throw new InvalidDataException(
                $"Unsupported weapon catalog revision {state.WeaponCatalogRevision}.");
        }
        if (state.WeaponCatalogRevision == CurrentWeaponCatalogRevision)
            return false;

        for (var index = 0; index < state.Characters.Count; index++)
        {
            var character = state.Characters[index];
            var migratedIds = new SortedSet<ushort>();
            if (character.OwnedWeaponIds is not null)
            {
                foreach (var weaponId in character.OwnedWeaponIds)
                {
                    if (weaponId == 0)
                        continue;
                    migratedIds.Add(weaponId == FormerStarterWeaponCatalogId
                        ? CharacterDefaults.FirstBattleStarterWeaponCatalogId
                        : weaponId);
                }
            }
            var equippedWeaponId = character.WeaponId == FormerStarterWeaponCatalogId
                ? CharacterDefaults.FirstBattleStarterWeaponCatalogId
                : character.WeaponId;
            if (equippedWeaponId != 0)
                migratedIds.Add(equippedWeaponId);
            var migratedWeapons = (character.Weapons ?? Array.Empty<WeaponInstance>())
                .Select(weapon => weapon is null
                    ? throw new InvalidDataException(
                        $"Character {character.Id} has a null weapon instance.")
                    : weapon.CatalogId == FormerStarterWeaponCatalogId
                        ? weapon with
                        {
                            CatalogId = CharacterDefaults.FirstBattleStarterWeaponCatalogId
                        }
                        : weapon)
                .OrderBy(weapon => weapon.Id)
                .ToArray();
            state.Characters[index] = character with
            {
                WeaponId = equippedWeaponId,
                OwnedWeaponIds = Array.AsReadOnly(migratedIds.ToArray()),
                Weapons = Array.AsReadOnly(migratedWeapons)
            };
        }
        state.WeaponCatalogRevision = CurrentWeaponCatalogRevision;
        return true;
    }

    private static bool MigrateWeaponInventory(State state)
    {
        if (state.WeaponInventoryRevision < 0 ||
            state.WeaponInventoryRevision > CurrentWeaponInventoryRevision)
        {
            throw new InvalidDataException(
                $"Unsupported weapon inventory revision {state.WeaponInventoryRevision}.");
        }
        if (state.WeaponInventoryRevision == CurrentWeaponInventoryRevision)
            return false;

        // Revision zero stored catalog IDs only.
        var usedWeaponInstanceIds = new HashSet<int>();
        foreach (var character in state.Characters)
        {
            foreach (var weapon in character.Weapons ?? Array.Empty<WeaponInstance>())
            {
                if (weapon is null)
                {
                    throw new InvalidDataException(
                        $"Character {character.Id} has a null weapon instance.");
                }
                weapon.Validate();
                if (!usedWeaponInstanceIds.Add(weapon.Id))
                {
                    throw new InvalidDataException(
                        $"Weapon-instance ID {weapon.Id} is owned more than once.");
                }
            }
        }
        var nextWeaponInstanceId = Math.Max(
            state.NextWeaponInstanceId,
            usedWeaponInstanceIds.Count == 0
                ? 1
                : checked(usedWeaponInstanceIds.Max() + 1));
        foreach (var characterIndex in Enumerable.Range(0, state.Characters.Count)
                     .OrderBy(index => state.Characters[index].Id)
                     .ThenBy(index => index))
        {
            var character = state.Characters[characterIndex];
            var legacyCatalogIds = NormalizeLegacyOwnedWeaponIds(character);
            var weapons = new List<WeaponInstance>(
                character.Weapons ?? Array.Empty<WeaponInstance>());
            foreach (var catalogId in legacyCatalogIds)
            {
                if (weapons.Any(weapon => weapon.CatalogId == catalogId))
                    continue;
                weapons.Add(WeaponInstance.CreateFresh(
                    checked(nextWeaponInstanceId++),
                    catalogId,
                    catalogRank: 0));
            }

            var equippedWeaponInstanceId = character.EquippedWeaponInstanceId;
            if (equippedWeaponInstanceId == 0 && character.WeaponId != 0)
            {
                equippedWeaponInstanceId = weapons
                    .OrderBy(weapon => weapon.Id)
                    .First(weapon => weapon.CatalogId == character.WeaponId)
                    .Id;
            }
            state.Characters[characterIndex] = character with
            {
                Weapons = Array.AsReadOnly(weapons.OrderBy(weapon => weapon.Id).ToArray()),
                EquippedWeaponInstanceId = equippedWeaponInstanceId
            };
        }
        state.NextWeaponInstanceId = nextWeaponInstanceId;
        state.WeaponInventoryRevision = CurrentWeaponInventoryRevision;
        return true;
    }

    private static bool NormalizeWeaponInventory(State state)
    {
        var changed = false;
        var weaponInstanceIds = new HashSet<int>();
        for (var index = 0; index < state.Characters.Count; index++)
        {
            var character = state.Characters[index];
            var weapons = character.Weapons
                ?? throw new InvalidDataException(
                    $"Character {character.Id} has a null weapon inventory.");
            foreach (var weapon in weapons)
            {
                if (weapon is null)
                {
                    throw new InvalidDataException(
                        $"Character {character.Id} has a null weapon instance.");
                }
                weapon.Validate();
                if (!weaponInstanceIds.Add(weapon.Id))
                {
                    throw new InvalidDataException(
                        $"Weapon-instance ID {weapon.Id} is owned more than once.");
                }
            }

            var normalizedCharacter = NormalizeCharacterWeaponInventory(character);
            if (!SequenceEqual(character.Weapons, normalizedCharacter.Weapons) ||
                character.WeaponId != normalizedCharacter.WeaponId ||
                !SequenceEqual(character.OwnedWeaponIds, normalizedCharacter.OwnedWeaponIds))
            {
                state.Characters[index] = normalizedCharacter;
                changed = true;
            }
        }

        var minimumNextWeaponInstanceId = weaponInstanceIds.Count == 0
            ? 1
            : checked(weaponInstanceIds.Max() + 1);
        if (state.NextWeaponInstanceId < minimumNextWeaponInstanceId)
        {
            state.NextWeaponInstanceId = minimumNextWeaponInstanceId;
            changed = true;
        }
        return changed;
    }

    private static bool NormalizeHouseFurniture(State state)
    {
        var changed = false;
        for (var index = 0; index < state.Characters.Count; index++)
        {
            var character = state.Characters[index];
            // A missing property is the intentional legacy marker.
            if (character.HouseFurniture is null)
                continue;
            var normalized = SnapshotHouseFurniture(character.HouseFurniture);
            if (FurnitureSequenceEqual(character.HouseFurniture, normalized))
                continue;
            state.Characters[index] = character with
            {
                HouseFurniture = Array.AsReadOnly(normalized)
            };
            changed = true;
        }
        return changed;
    }

    private static HouseFurnitureItem[] SnapshotHouseFurniture(
        IReadOnlyList<HouseFurnitureItem> items)
    {
        if (items.Count > byte.MaxValue)
            throw new InvalidDataException("A House cannot own more than 255 furniture rows.");
        var slots = new HashSet<byte>();
        var snapshot = new HouseFurnitureItem[items.Count];
        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index] ??
                throw new InvalidDataException("A House furniture row is null.");
            var owned = item.Snapshot();
            if (!slots.Add(owned.Slot))
                throw new InvalidDataException($"Furniture slot {owned.Slot} is duplicated.");
            snapshot[index] = owned;
        }
        Array.Sort(snapshot, static (left, right) => left.Slot.CompareTo(right.Slot));
        return snapshot;
    }

    private static Character SnapshotCharacter(Character character)
        => character.HouseFurniture is null
            ? character
            : character with
            {
                HouseFurniture = Array.AsReadOnly(
                    SnapshotHouseFurniture(character.HouseFurniture))
            };

    private static bool FurnitureSequenceEqual(
        IReadOnlyList<HouseFurnitureItem> left,
        IReadOnlyList<HouseFurnitureItem> right)
    {
        if (left.Count != right.Count)
            return false;
        for (var index = 0; index < left.Count; index++)
        {
            var a = left[index];
            var b = right[index];
            if (a is null || b is null ||
                a.Slot != b.Slot ||
                a.Orientation != b.Orientation ||
                a.TemplateId != b.TemplateId ||
                a.X != b.X || a.Y != b.Y || a.Z != b.Z ||
                a.WirePrefix is null || b.WirePrefix is null ||
                !a.WirePrefix.SequenceEqual(b.WirePrefix))
            {
                return false;
            }
        }
        return true;
    }

    private static Character NormalizeCharacterWeaponInventory(Character character)
    {
        var weapons = character.Weapons
            ?? throw new InvalidDataException(
                $"Character {character.Id} has a null weapon inventory.");
        var orderedWeapons = weapons.OrderBy(weapon => weapon.Id).ToArray();
        if (orderedWeapons.Select(weapon => weapon.Id).Distinct().Count() != orderedWeapons.Length)
        {
            throw new InvalidDataException(
                $"Character {character.Id} owns duplicate weapon-instance IDs.");
        }

        if (character.EquippedWeaponInstanceId < 0)
        {
            throw new InvalidDataException(
                $"Character {character.Id} has a negative equipped weapon-instance ID.");
        }
        var equippedWeapon = character.EquippedWeaponInstanceId == 0
            ? null
            : orderedWeapons.FirstOrDefault(
                weapon => weapon.Id == character.EquippedWeaponInstanceId)
                ?? throw new InvalidDataException(
                    $"Character {character.Id} does not own equipped weapon instance " +
                    $"{character.EquippedWeaponInstanceId}.");

        var ids = new SortedSet<ushort>();
        foreach (var weapon in orderedWeapons)
            ids.Add(weapon.CatalogId);
        return character with
        {
            WeaponId = equippedWeapon?.CatalogId ?? 0,
            OwnedWeaponIds = Array.AsReadOnly(ids.ToArray()),
            Weapons = Array.AsReadOnly(orderedWeapons)
        };
    }

    private static IReadOnlyList<ushort> NormalizeLegacyOwnedWeaponIds(Character character)
    {
        var ids = new SortedSet<ushort>();
        if (character.OwnedWeaponIds is not null)
        {
            foreach (var weaponId in character.OwnedWeaponIds)
            {
                if (weaponId != 0)
                    ids.Add(weaponId);
            }
        }
        if (character.WeaponId != 0)
            ids.Add(character.WeaponId);
        return ids.ToArray();
    }

    private static int AllocateWeaponInstanceId(State state)
    {
        if (state.NextWeaponInstanceId <= 0)
            throw new InvalidDataException("The next weapon-instance ID must be positive.");
        return checked(state.NextWeaponInstanceId++);
    }

    private static int CurrentUnixTimeSeconds() =>
        checked((int)DateTimeOffset.UtcNow.ToUnixTimeSeconds());

    private static bool SequenceEqual<T>(IReadOnlyList<T>? left, IReadOnlyList<T> right) =>
        left is not null && left.SequenceEqual(right);

    private static void ValidateUsername(string username)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(username);
        if (username.Length is < 3 or > 32 ||
            username.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not '_' and not '-'))
        {
            throw new ArgumentException(
                "Account names must contain 3-32 ASCII letters, digits, underscores, or hyphens.",
                nameof(username));
        }
    }

    private static bool IsValidCharacterName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl))
            return false;
        return Encoding.UTF8.GetByteCount(name) <= 30;
    }
}
