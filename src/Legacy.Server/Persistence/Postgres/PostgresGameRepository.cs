using System.Data;
using System.Text;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence.Gateway;
using Legacy.Server.Security;
using Npgsql;

namespace Legacy.Server.Persistence.Postgres;

/// <summary>The game state in PostgreSQL (<c>storage.provider: "postgres"</c>).</summary>
public sealed partial class PostgresGameRepository : IGameRepository, IDisposable
{
    private const string CharacterColumns =
        "c.id, c.account_id, c.name, c.origin, c.gender, c.body_type, c.face, c.hairstyle, c.personality, " +
        "c.skin_color, c.hair_color, c.eye_color, c.head_equipment_id, c.torso_equipment_id, c.arms_equipment_id, " +
        "c.legs_equipment_id, c.cape_equipment_id, c.server_id, c.saved_at, c.created_at, c.first_battle_completed, " +
        "c.force, c.equipped_weapon_instance_id, c.house_furniture_owned";

    private NpgsqlDataSource _data;

    public PostgresGameRepository(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        _connectionString = connectionString;
        try
        {
            _data = NpgsqlDataSource.Create(connectionString);
        }
        catch (ArgumentException)
        {
            // Npgsql's message quotes the part it could not read, which may be part of the password.
            throw new InvalidDataException(
                "The PostgreSQL connection string cannot be read (quote a password that holds ';' or '=').");
        }
        try
        {
            PostgresSchema.EnsureCurrent(_data);
        }
        catch (NpgsqlException exception)
        {
            _data.Dispose();
            throw new IOException($"PostgreSQL is not reachable: {exception.Message}", exception);
        }
    }

    /// <summary>Opens the database named by <c>storage.path</c> (see <see cref="PostgresConnectionSource"/>).</summary>
    public static PostgresGameRepository Open(string connectionFile)
    {
        var connectionString = PostgresConnectionSource.Resolve(connectionFile);
        var repository = new PostgresGameRepository(connectionString);
        ConsoleLog.Info($"Storage: {PostgresConnectionSource.Describe(connectionFile, connectionString)}, schema version " +
            $"{PostgresSchema.CurrentVersion}.");
        return repository;
    }

    public void Dispose()
    {
        _data.Dispose();
        _patient?.Dispose();
        _asBefore?.Dispose();
        _results?.Dispose();
        _playerResults?.Dispose();
    }

    public Account? Authenticate(string username, string password)
    {
        if (string.IsNullOrEmpty(username))
            return null;
        var account = Run((connection, transaction) => ReadAccount(connection, transaction, username, activeOnly: true));
        if (account is null || !PasswordHasher.Verify(password, account.Password))
            return null;
        Run((connection, transaction) =>
        {
            using var command = new NpgsqlCommand("update accounts set last_login_at = now() where id = @id", connection, transaction);
            command.Parameters.AddWithValue("id", account.Id);
            return command.ExecuteNonQuery();
        });
        return account;
    }

    public Account CreateAccount(string username, string password)
    {
        ValidateUsername(username);
        ArgumentException.ThrowIfNullOrWhiteSpace(password);
        // A taken name is refused before the password hash (210,000 rounds), as the JSON store does.
        if (Read((connection, transaction) => ReadAccount(connection, transaction, username, activeOnly: false)) is not null)
            throw new InvalidOperationException("That account name already exists.");
        var credential = PasswordHasher.Create(password);
        try
        {
            return Run((connection, transaction) =>
            {
                // Checked first so a taken name does not use up an id; the unique index still decides a race.
                if (ReadAccount(connection, transaction, username, activeOnly: false) is not null)
                    throw new InvalidOperationException("That account name already exists.");
                using var command = new NpgsqlCommand(
                    "insert into accounts (username, password_algorithm, password_iterations, password_salt, " +
                    "password_hash, eula_accepted, created_at) values (@u, @alg, @it, @salt, @hash, false, @at) returning id",
                    connection, transaction);
                var createdAt = Microseconds(DateTimeOffset.UtcNow);
                command.Parameters.AddWithValue("u", username);
                command.Parameters.AddWithValue("alg", credential.Algorithm);
                command.Parameters.AddWithValue("it", credential.Iterations);
                command.Parameters.AddWithValue("salt", credential.Salt);
                command.Parameters.AddWithValue("hash", credential.Hash);
                command.Parameters.AddWithValue("at", createdAt);
                var id = (int)command.ExecuteScalar()!;
                return new Account(id, username, credential, false, createdAt);
            });
        }
        catch (IOException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw new InvalidOperationException("That account name already exists.");
        }
    }

    public bool SetEulaAccepted(int accountId) => Run((connection, transaction) =>
    {
        using var command = new NpgsqlCommand(
            "update accounts set eula_accepted = true where id = @id returning id", connection, transaction);
        command.Parameters.AddWithValue("id", accountId);
        return command.ExecuteScalar() is not null;
    });

    public IReadOnlyList<Character> GetCharacters(int accountId) => Read((connection, transaction) =>
        (IReadOnlyList<Character>)ReadCharacters(connection, transaction, "c.account_id = @a", accountId, 0, false));

    public Character? GetCharacter(int accountId, int characterId) =>
        Read((connection, transaction) => ReadCharacter(connection, transaction, accountId, characterId, forUpdate: false));

    public bool IsCharacterOwnedBy(int accountId, int characterId) => Run((connection, transaction) =>
    {
        using var command = new NpgsqlCommand(
            "select 1 from characters where account_id = @a and id = @c", connection, transaction);
        command.Parameters.AddWithValue("a", accountId);
        command.Parameters.AddWithValue("c", characterId);
        return command.ExecuteScalar() is not null;
    });

    public Character? EnsureCharacterHasWeapon(int accountId, int characterId, ushort weaponCatalogId, byte catalogRank)
    {
        if (weaponCatalogId == 0)
            throw new ArgumentOutOfRangeException(nameof(weaponCatalogId));
        _ = WeaponInstance.GetBaseMaximumTemperCapacity(catalogRank);
        return Run((connection, transaction) =>
        {
            var character = ReadCharacter(connection, transaction, accountId, characterId, forUpdate: true);
            if (character is null)
                return null;
            var existing = character.Weapons.FirstOrDefault(weapon => weapon.CatalogId == weaponCatalogId);
            if (existing is not null)
            {
                if (character.EquippedWeaponInstanceId != 0)
                    return character;
                SetEquippedWeapon(connection, transaction, characterId, existing.Id);
                return ReadCharacter(connection, transaction, accountId, characterId, forUpdate: false);
            }
            var weapon = WeaponInstance.CreateFresh(
                AllocateWeaponInstanceId(connection, transaction), weaponCatalogId, catalogRank);
            WriteWeapon(connection, transaction, characterId, weapon);
            SetEquippedWeapon(connection, transaction, characterId,
                character.EquippedWeaponInstanceId == 0 ? weapon.Id : character.EquippedWeaponInstanceId);
            return ReadCharacter(connection, transaction, accountId, characterId, forUpdate: false);
        });
    }

    public Character? EquipOwnedWeapon(int accountId, int characterId, int weaponInstanceId)
    {
        if (weaponInstanceId <= 0)
            return null;
        return Run((connection, transaction) =>
        {
            var character = ReadCharacter(connection, transaction, accountId, characterId, forUpdate: true);
            if (character is null || character.Weapons.All(weapon => weapon.Id != weaponInstanceId))
                return null;
            if (character.EquippedWeaponInstanceId == weaponInstanceId)
                return character;
            SetEquippedWeapon(connection, transaction, characterId, weaponInstanceId);
            return ReadCharacter(connection, transaction, accountId, characterId, forUpdate: false);
        });
    }

    public Character? UpdateCharacterEquipment(int accountId, int characterId, IReadOnlyList<ushort> equipmentIds)
    {
        ArgumentNullException.ThrowIfNull(equipmentIds);
        if (equipmentIds.Count != 5)
            throw new ArgumentException("Five equipment IDs are required.", nameof(equipmentIds));
        return Run((connection, transaction) =>
        {
            Touched(characterId);
            using var command = new NpgsqlCommand(
                "update characters set head_equipment_id = @h, torso_equipment_id = @t, arms_equipment_id = @ar, " +
                "legs_equipment_id = @l, cape_equipment_id = @c, saved_at = @s where account_id = @a and id = @id " +
                "returning id", connection, transaction);
            command.Parameters.AddWithValue("h", (int)equipmentIds[0]);
            command.Parameters.AddWithValue("t", (int)equipmentIds[1]);
            command.Parameters.AddWithValue("ar", (int)equipmentIds[2]);
            command.Parameters.AddWithValue("l", (int)equipmentIds[3]);
            command.Parameters.AddWithValue("c", (int)equipmentIds[4]);
            command.Parameters.AddWithValue("s", (long)CurrentUnixTimeSeconds());
            command.Parameters.AddWithValue("a", accountId);
            command.Parameters.AddWithValue("id", characterId);
            return command.ExecuteScalar() is null
                ? null
                : ReadCharacter(connection, transaction, accountId, characterId, forUpdate: false);
        });
    }

    public Character? UpdateHouseFurniture(int accountId, int characterId, IReadOnlyList<HouseFurnitureItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var snapshot = SnapshotHouseFurniture(items);
        return Run((connection, transaction) =>
        {
            Touched(characterId);
            using (var owner = new NpgsqlCommand(
                "update characters set house_furniture_owned = true, saved_at = @s where account_id = @a and id = @c " +
                "returning id", connection, transaction))
            {
                owner.Parameters.AddWithValue("s", (long)CurrentUnixTimeSeconds());
                owner.Parameters.AddWithValue("a", accountId);
                owner.Parameters.AddWithValue("c", characterId);
                if (owner.ExecuteScalar() is null)
                    return null;
            }
            using (var clear = new NpgsqlCommand("delete from house_furniture where character_id = @c", connection, transaction))
            {
                clear.Parameters.AddWithValue("c", characterId);
                clear.ExecuteNonQuery();
            }
            foreach (var item in snapshot)
                WriteFurniture(connection, transaction, characterId, item);
            return ReadCharacter(connection, transaction, accountId, characterId, forUpdate: false);
        });
    }

    public Character? MarkFirstBattleCompleted(int accountId, int characterId) => Run((connection, transaction) =>
    {
        Touched(characterId);
        using var command = new NpgsqlCommand(
            "update characters set first_battle_completed = true where account_id = @a and id = @c returning id",
            connection, transaction);
        command.Parameters.AddWithValue("a", accountId);
        command.Parameters.AddWithValue("c", characterId);
        return command.ExecuteScalar() is null
            ? null
            : ReadCharacter(connection, transaction, accountId, characterId, forUpdate: false);
    });

    public bool IsCharacterNameAvailable(string name)
    {
        if (!IsValidCharacterName(name))
            return false;
        return Run((connection, transaction) =>
        {
            using var command = new NpgsqlCommand(
                "select 1 from characters where name_key = @k", connection, transaction);
            command.Parameters.AddWithValue("k", NameKeys.Of(name));
            return command.ExecuteScalar() is null;
        });
    }

    public Character? CreateCharacter(int accountId, CharacterAppearance appearance, int maximumCharacters) =>
        CreateCharacter(accountId, appearance, maximumCharacters, atOrigin: false);

    private Character? CreateCharacter(int accountId, CharacterAppearance appearance, int maximumCharacters, bool atOrigin)
    {
        ArgumentNullException.ThrowIfNull(appearance);
        if (maximumCharacters <= 0)
            throw new ArgumentOutOfRangeException(nameof(maximumCharacters));
        if (!IsValidCharacterName(appearance.Name))
            return null;
        try
        {
            return Run((connection, transaction) =>
            {
                // The account row lock serializes the character count of one account.
                using (var account = new NpgsqlCommand(
                    "select 1 from accounts where id = @a for update", connection, transaction))
                {
                    account.Parameters.AddWithValue("a", accountId);
                    if (account.ExecuteScalar() is null)
                        return null;
                }
                using (var count = new NpgsqlCommand(
                    "select count(*) from characters where account_id = @a", connection, transaction))
                {
                    count.Parameters.AddWithValue("a", accountId);
                    if ((long)count.ExecuteScalar()! >= maximumCharacters)
                        return null;
                }
                if (atOrigin) { if (ReadNameHolders(connection, transaction, appearance.Name).Any(holder => Game.NameOrigin.Of(holder.Origin, holder.ServerId) == appearance.Origin)) return null; } else
                using (var taken = new NpgsqlCommand(
                    "select 1 from characters where name_key = @k", connection, transaction))
                {
                    taken.Parameters.AddWithValue("k", NameKeys.Of(appearance.Name));
                    if (taken.ExecuteScalar() is not null)
                        return null;
                }
                int id;
                using (var insert = new NpgsqlCommand(
                    "insert into characters (account_id, name, name_key, origin, gender, body_type, face, hairstyle, " +
                    "personality, skin_color, hair_color, eye_color, server_id, saved_at, created_at, force) values (@a, @n, " +
                    "@k, @o, @g, @b, @f, @h, @p, @sk, @hc, @ec, 1, @s, @at, @force) returning id", connection, transaction))
                {
                    var p = insert.Parameters;
                    p.AddWithValue("a", accountId);
                    p.AddWithValue("n", appearance.Name);
                    p.AddWithValue("k", NameKeys.Of(appearance.Name));
                    p.AddWithValue("o", appearance.Origin);
                    p.AddWithValue("g", (short)appearance.Gender);
                    p.AddWithValue("b", (short)appearance.BodyType);
                    p.AddWithValue("f", appearance.Face);
                    p.AddWithValue("h", appearance.Hairstyle);
                    p.AddWithValue("p", (short)appearance.Personality);
                    p.AddWithValue("sk", appearance.SkinColor);
                    p.AddWithValue("hc", appearance.HairColor);
                    p.AddWithValue("ec", appearance.EyeColor);
                    p.AddWithValue("s", (long)CurrentUnixTimeSeconds());
                    p.AddWithValue("at", Microseconds(DateTimeOffset.UtcNow));
                    p.AddWithValue("force", (short)appearance.Force);
                    id = (int)insert.ExecuteScalar()!;
                }
                Touched(id);
                using (var progress = new NpgsqlCommand(
                    "insert into character_progress (character_id) values (@c)", connection, transaction))
                {
                    progress.Parameters.AddWithValue("c", id);
                    progress.ExecuteNonQuery();
                }
                return ReadCharacter(connection, transaction, accountId, id, forUpdate: false);
            });
        }
        catch (IOException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // Another creation took the name (under testing.sameName retail, the name and the origin) between the check and the insert.
            return null;
        }
    }

    public bool DeleteCharacter(int accountId, int characterId) => Run((connection, transaction) =>
    {
        Touched(characterId);
        using var command = new NpgsqlCommand(
            "delete from characters where account_id = @a and id = @c", connection, transaction);
        command.Parameters.AddWithValue("a", accountId);
        command.Parameters.AddWithValue("c", characterId);
        return command.ExecuteNonQuery() == 1;
    });

    /// <summary>Runs one transaction; a database failure becomes an <see cref="IOException"/>.</summary>
    private T Run<T>(Func<NpgsqlConnection, NpgsqlTransaction, T> work,
        IsolationLevel isolation = IsolationLevel.ReadCommitted)
    {
        // Inside a player's request that applied battle results first: nothing once its time is spent (ResultQueue.cs).
        var request = t_results ? null : RequestMilliseconds();
        var outer = EnterRun();
        var breaker = CallBreaker;
        var pass = BreakerPass.Closed;
        long? started = null;
        NpgsqlConnection? opened = null;
        try
        {
            if (breaker is not null)
            {
                pass = breaker.Enter();
                started = breaker.Begin();
            }
            using var connection = Source.OpenConnection();
            opened = connection;
            using var transaction = connection.BeginTransaction(isolation);
            if (request is not null)
                LimitToRequest(connection, transaction, Math.Max(1, RequestMilliseconds() ?? 1));
            var result = work(connection, transaction);
            transaction.Commit();
            breaker?.Succeeded(pass);
            return result;
        }
        catch (Exception failure) when (StorageBreaker.Saw(breaker, pass, failure, opened, started) is NpgsqlException exception)
        {
            throw new IOException($"PostgreSQL: {exception.Message}", exception);
        }
        finally
        {
            if (started is not null)
                breaker!.End();
            // After the commit (the connection is back in the pool): the characters written get a new version.
            ExitRun(outer);
        }
    }

    private T Read<T>(Func<NpgsqlConnection, NpgsqlTransaction, T> work) => Run(work, IsolationLevel.RepeatableRead);

    private static Account? ReadAccount(NpgsqlConnection connection, NpgsqlTransaction transaction, string username,
        bool activeOnly)
    {
        using var command = new NpgsqlCommand(
            "select id, username, password_algorithm, password_iterations, password_salt, password_hash, " +
            "eula_accepted, created_at from accounts where lower(username) = lower(@u)" +
            (activeOnly ? " and not is_banned" : ""), connection, transaction);
        command.Parameters.AddWithValue("u", username);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
            return null;
        return new Account(reader.GetInt32(0), reader.GetString(1),
            new PasswordCredential(reader.GetString(2), reader.GetInt32(3), reader.GetString(4), reader.GetString(5)),
            reader.GetBoolean(6), ReadTime(reader, 7));
    }

    private static Character? ReadCharacter(NpgsqlConnection connection, NpgsqlTransaction transaction, int accountId,
        int characterId, bool forUpdate) =>
        ReadCharacters(connection, transaction, "c.account_id = @a and c.id = @c", accountId, characterId, forUpdate)
            .FirstOrDefault();

    /// <summary>Characters matching <paramref name="filter"/> (parameters @a and @c) with their weapons and furniture.</summary>
    private static List<Character> ReadCharacters(NpgsqlConnection connection, NpgsqlTransaction transaction,
        string filter, int accountId, int characterId, bool forUpdate)
    {
        var rows = new List<(Character Character, int Equipped, bool FurnitureOwned)>();
        using (var command = new NpgsqlCommand(
            $"select {CharacterColumns} from characters c where {filter} order by c.id{(forUpdate ? " for update" : "")}",
            connection, transaction))
        {
            command.Parameters.AddWithValue("a", accountId);
            command.Parameters.AddWithValue("c", characterId);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var character = new Character(
                    reader.GetInt32(0), reader.GetInt32(1), reader.GetString(2), reader.GetInt16(3),
                    checked((byte)reader.GetInt16(4)), checked((byte)reader.GetInt16(5)), reader.GetInt16(6),
                    reader.GetInt16(7), checked((byte)reader.GetInt16(8)), reader.GetInt16(9), reader.GetInt16(10),
                    reader.GetInt16(11), checked((ushort)reader.GetInt32(12)), checked((ushort)reader.GetInt32(13)),
                    checked((ushort)reader.GetInt32(14)), checked((ushort)reader.GetInt32(15)),
                    checked((ushort)reader.GetInt32(16)), 0, checked((byte)reader.GetInt16(17)),
                    checked((int)reader.GetInt64(18)), ReadTime(reader, 19), reader.GetBoolean(20))
                {
                    Force = checked((byte)reader.GetInt16(21)),
                };
                rows.Add((character, reader.GetInt32(22), reader.GetBoolean(23)));
            }
        }
        if (rows.Count == 0)
            return [];
        var ids = rows.Select(row => row.Character.Id).ToArray();
        var weapons = ids.ToDictionary(id => id, _ => new List<WeaponInstance>());
        using (var command = new NpgsqlCommand(
            $"select character_id, {WeaponColumns} from weapons where character_id = any(@ids) order by id",
            connection, transaction))
        {
            command.Parameters.AddWithValue("ids", ids);
            using var reader = command.ExecuteReader();
            while (reader.Read())
                weapons[reader.GetInt32(0)].Add(ReadWeapon(reader, 1));
        }
        var furniture = ids.ToDictionary(id => id, _ => new List<HouseFurnitureItem>());
        using (var command = new NpgsqlCommand(
            "select character_id, slot, wire_prefix, orientation, template_id, x, y, z from house_furniture " +
            "where character_id = any(@ids) order by slot", connection, transaction))
        {
            command.Parameters.AddWithValue("ids", ids);
            using var reader = command.ExecuteReader();
            while (reader.Read())
                furniture[reader.GetInt32(0)].Add(new HouseFurnitureItem(
                    checked((byte)reader.GetInt16(1)), (byte[])reader[2], checked((byte)reader.GetInt16(3)),
                    checked((ushort)reader.GetInt32(4)), checked((ushort)reader.GetInt32(5)),
                    checked((ushort)reader.GetInt32(6)), checked((ushort)reader.GetInt32(7))).Validate());
        }
        return rows.Select(row => WithInventory(row.Character, weapons[row.Character.Id], row.Equipped,
            row.FurnitureOwned ? furniture[row.Character.Id] : null)).ToList();
    }

    /// <summary>
    /// The character with its weapons ordered by id, the equipped copy and the two catalog projections (<see cref="Character.WeaponId"/>,
    /// <see cref="Character.OwnedWeaponIds"/>) derived from them.
    /// </summary>
    private static Character WithInventory(Character character, List<WeaponInstance> weapons, int equippedWeaponInstanceId,
        List<HouseFurnitureItem>? furniture)
    {
        var equipped = equippedWeaponInstanceId == 0
            ? null
            : weapons.FirstOrDefault(weapon => weapon.Id == equippedWeaponInstanceId)
                ?? throw new InvalidDataException(
                    $"Character {character.Id} does not own equipped weapon instance {equippedWeaponInstanceId}.");
        return character with
        {
            WeaponId = equipped?.CatalogId ?? 0,
            OwnedWeaponIds = Array.AsReadOnly(weapons.Select(weapon => weapon.CatalogId).Distinct().Order().ToArray()),
            Weapons = Array.AsReadOnly(weapons.ToArray()),
            EquippedWeaponInstanceId = equippedWeaponInstanceId,
            HouseFurniture = furniture is null ? null : Array.AsReadOnly(furniture.ToArray()),
        };
    }

    /// <summary>
    /// Locks several characters at once, always in id order, so two transactions over the same players (two battles ending together) wait
    /// for each other instead of deadlocking.
    /// </summary>
    private static void LockCharactersInOrder(NpgsqlConnection connection, NpgsqlTransaction transaction, IEnumerable<int> ids)
    {
        using var command = new NpgsqlCommand(
            "select id from characters where id = any(@ids) order by id for update", connection, transaction);
        command.Parameters.AddWithValue("ids", ids.Distinct().Order().ToArray());
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
        }
    }

    private static void SetEquippedWeapon(NpgsqlConnection connection, NpgsqlTransaction transaction, int characterId,
        int weaponInstanceId)
    {
        Touched(characterId);
        using var command = new NpgsqlCommand(
            "update characters set equipped_weapon_instance_id = @w, saved_at = @s where id = @c", connection, transaction);
        command.Parameters.AddWithValue("w", weaponInstanceId);
        command.Parameters.AddWithValue("s", (long)CurrentUnixTimeSeconds());
        command.Parameters.AddWithValue("c", characterId);
        command.ExecuteNonQuery();
    }

    private static void TouchCharacter(NpgsqlConnection connection, NpgsqlTransaction transaction, int characterId)
    {
        Touched(characterId);
        using var command = new NpgsqlCommand("update characters set saved_at = @s where id = @c", connection, transaction);
        command.Parameters.AddWithValue("s", (long)CurrentUnixTimeSeconds());
        command.Parameters.AddWithValue("c", characterId);
        command.ExecuteNonQuery();
    }

    private static void WriteFurniture(NpgsqlConnection connection, NpgsqlTransaction transaction, int characterId,
        HouseFurnitureItem item)
    {
        Touched(characterId);
        using var command = new NpgsqlCommand(
            "insert into house_furniture (character_id, slot, wire_prefix, orientation, template_id, x, y, z) " +
            "values (@c, @slot, @prefix, @o, @t, @x, @y, @z)", connection, transaction);
        command.Parameters.AddWithValue("c", characterId);
        command.Parameters.AddWithValue("slot", (short)item.Slot);
        command.Parameters.AddWithValue("prefix", item.WirePrefix);
        command.Parameters.AddWithValue("o", (short)item.Orientation);
        command.Parameters.AddWithValue("t", (int)item.TemplateId);
        command.Parameters.AddWithValue("x", (int)item.X);
        command.Parameters.AddWithValue("y", (int)item.Y);
        command.Parameters.AddWithValue("z", (int)item.Z);
        command.ExecuteNonQuery();
    }

    private static HouseFurnitureItem[] SnapshotHouseFurniture(IReadOnlyList<HouseFurnitureItem> items)
    {
        if (items.Count > byte.MaxValue)
            throw new InvalidDataException("A House cannot own more than 255 furniture rows.");
        var slots = new HashSet<byte>();
        var snapshot = new HouseFurnitureItem[items.Count];
        for (var index = 0; index < items.Count; index++)
        {
            var owned = (items[index] ?? throw new InvalidDataException("A House furniture row is null.")).Snapshot();
            if (!slots.Add(owned.Slot))
                throw new InvalidDataException($"Furniture slot {owned.Slot} is duplicated.");
            snapshot[index] = owned;
        }
        Array.Sort(snapshot, static (left, right) => left.Slot.CompareTo(right.Slot));
        return snapshot;
    }

    /// <summary>PostgreSQL keeps microseconds; a time written is cut to them so it reads back equal.</summary>
    internal static DateTimeOffset Microseconds(DateTimeOffset value)
    {
        var utc = value.ToUniversalTime();
        return new DateTimeOffset(utc.Ticks - utc.Ticks % 10, TimeSpan.Zero);
    }

    private static DateTimeOffset ReadTime(NpgsqlDataReader reader, int column) =>
        new(DateTime.SpecifyKind(reader.GetDateTime(column), DateTimeKind.Utc));

    private static int CurrentUnixTimeSeconds() => checked((int)DateTimeOffset.UtcNow.ToUnixTimeSeconds());

    private static void ValidateUsername(string username)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(username);
        if (username.Length is < 3 or > 32 ||
            username.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not '_' and not '-'))
        {
            throw new ArgumentException(
                "Account names must contain 3-32 ASCII letters, digits, underscores, or hyphens.", nameof(username));
        }
    }

    private static bool IsValidCharacterName(string name) =>
        !string.IsNullOrWhiteSpace(name) && !name.Any(char.IsControl) && Encoding.UTF8.GetByteCount(name) <= 30;
}
