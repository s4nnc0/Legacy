using Legacy.Server.Domain;
using Npgsql;

namespace Legacy.Server.Persistence.Postgres;

/// <summary>Weapon copies: one <c>weapons</c> row per <see cref="WeaponInstance"/>, every field in its own column.</summary>
public sealed partial class PostgresGameRepository
{
    private const string WeaponColumns =
        "id, catalog_id, usage, " +
        "attack_temper_adjustment, damage_temper_adjustment, defense_temper_adjustment, life_temper_adjustment, " +
        "musou_temper_adjustment, maximum_temper_capacity, " +
        "attack_temper_level, damage_temper_level, defense_temper_level, life_temper_level, musou_temper_level, " +
        "emblem1_override, emblem6_override, " +
        "attack_base_value_delta, damage_base_value_delta, defense_base_value_delta, life_base_value_delta, " +
        "musou_base_value_delta, speed_base_value_delta, jump_ability_base_value_delta, " +
        "attack_increase_value_delta, damage_increase_value_delta, defense_increase_value_delta, " +
        "life_increase_value_delta, musou_increase_value_delta, " +
        "emblem_modification_flags, used_modification_points, " +
        "attack_special_upgrade, damage_special_upgrade, defense_special_upgrade, life_special_upgrade, " +
        "musou_special_upgrade, temper_durability, is_locked, element_type, element_level, " +
        "elemental_special_upgrade_bars, elemental_durability, chi_level, chi_type, stored_chi_progress, " +
        "reserved_c8, reserved_c9, reserved_c11";

    private static readonly string[] WeaponColumnNames =
        WeaponColumns.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    private static readonly string UpsertWeaponSql =
        $"insert into weapons (character_id, {WeaponColumns}) values (@character_id, " +
        string.Join(", ", WeaponColumnNames.Select(name => "@" + name)) + ") on conflict (id) do update set " +
        string.Join(", ", WeaponColumnNames.Skip(1).Select(name => $"{name} = excluded.{name}")) +
        " where weapons.character_id = excluded.character_id";

    private static WeaponInstance ReadWeapon(NpgsqlDataReader reader, int first)
    {
        var column = first;
        byte U8() => checked((byte)reader.GetInt16(column++));
        sbyte S8() => checked((sbyte)reader.GetInt16(column++));
        var id = reader.GetInt32(column++);
        var catalogId = checked((ushort)reader.GetInt32(column++));
        var usage = U8();
        var attackAdjustment = U8();
        var damageAdjustment = U8();
        var defenseAdjustment = U8();
        var lifeAdjustment = U8();
        var musouAdjustment = U8();
        var capacity = U8();
        var weapon = new WeaponInstance(id, catalogId, capacity)
        {
            Usage = usage,
            AttackTemperAdjustment = attackAdjustment,
            DamageTemperAdjustment = damageAdjustment,
            DefenseTemperAdjustment = defenseAdjustment,
            LifeTemperAdjustment = lifeAdjustment,
            MusouTemperAdjustment = musouAdjustment,
            AttackTemperLevel = U8(),
            DamageTemperLevel = U8(),
            DefenseTemperLevel = U8(),
            LifeTemperLevel = U8(),
            MusouTemperLevel = U8(),
            Emblem1Override = U8(),
            Emblem6Override = U8(),
            AttackBaseValueDelta = S8(),
            DamageBaseValueDelta = S8(),
            DefenseBaseValueDelta = S8(),
            LifeBaseValueDelta = S8(),
            MusouBaseValueDelta = S8(),
            SpeedBaseValueDelta = S8(),
            JumpAbilityBaseValueDelta = S8(),
            AttackIncreaseValueDelta = S8(),
            DamageIncreaseValueDelta = S8(),
            DefenseIncreaseValueDelta = S8(),
            LifeIncreaseValueDelta = S8(),
            MusouIncreaseValueDelta = S8(),
            EmblemModificationFlags = U8(),
            UsedModificationPoints = U8(),
            AttackSpecialUpgrade = U8(),
            DamageSpecialUpgrade = U8(),
            DefenseSpecialUpgrade = U8(),
            LifeSpecialUpgrade = U8(),
            MusouSpecialUpgrade = U8(),
            TemperDurability = U8(),
            IsLocked = reader.GetBoolean(column++),
            ElementType = U8(),
            ElementLevel = U8(),
            ElementalSpecialUpgradeBars = U8(),
            ElementalDurability = U8(),
            ChiLevel = U8(),
            ChiType = U8(),
            StoredChiProgress = U8(),
            ReservedC8 = U8(),
            ReservedC9 = U8(),
            ReservedC11 = U8(),
        };
        return weapon.Validate();
    }

    private static void WriteWeapon(NpgsqlConnection connection, NpgsqlTransaction transaction, int characterId,
        WeaponInstance weapon)
    {
        weapon.Validate();
        Touched(characterId);
        using var command = new NpgsqlCommand(UpsertWeaponSql, connection, transaction);
        var p = command.Parameters;
        p.AddWithValue("character_id", characterId);
        p.AddWithValue("id", weapon.Id);
        p.AddWithValue("catalog_id", (int)weapon.CatalogId);
        void U8(string name, byte value) => p.AddWithValue(name, (short)value);
        void S8(string name, sbyte value) => p.AddWithValue(name, (short)value);
        U8("usage", weapon.Usage);
        U8("attack_temper_adjustment", weapon.AttackTemperAdjustment);
        U8("damage_temper_adjustment", weapon.DamageTemperAdjustment);
        U8("defense_temper_adjustment", weapon.DefenseTemperAdjustment);
        U8("life_temper_adjustment", weapon.LifeTemperAdjustment);
        U8("musou_temper_adjustment", weapon.MusouTemperAdjustment);
        U8("maximum_temper_capacity", weapon.MaximumTemperCapacity);
        U8("attack_temper_level", weapon.AttackTemperLevel);
        U8("damage_temper_level", weapon.DamageTemperLevel);
        U8("defense_temper_level", weapon.DefenseTemperLevel);
        U8("life_temper_level", weapon.LifeTemperLevel);
        U8("musou_temper_level", weapon.MusouTemperLevel);
        U8("emblem1_override", weapon.Emblem1Override);
        U8("emblem6_override", weapon.Emblem6Override);
        S8("attack_base_value_delta", weapon.AttackBaseValueDelta);
        S8("damage_base_value_delta", weapon.DamageBaseValueDelta);
        S8("defense_base_value_delta", weapon.DefenseBaseValueDelta);
        S8("life_base_value_delta", weapon.LifeBaseValueDelta);
        S8("musou_base_value_delta", weapon.MusouBaseValueDelta);
        S8("speed_base_value_delta", weapon.SpeedBaseValueDelta);
        S8("jump_ability_base_value_delta", weapon.JumpAbilityBaseValueDelta);
        S8("attack_increase_value_delta", weapon.AttackIncreaseValueDelta);
        S8("damage_increase_value_delta", weapon.DamageIncreaseValueDelta);
        S8("defense_increase_value_delta", weapon.DefenseIncreaseValueDelta);
        S8("life_increase_value_delta", weapon.LifeIncreaseValueDelta);
        S8("musou_increase_value_delta", weapon.MusouIncreaseValueDelta);
        U8("emblem_modification_flags", weapon.EmblemModificationFlags);
        U8("used_modification_points", weapon.UsedModificationPoints);
        U8("attack_special_upgrade", weapon.AttackSpecialUpgrade);
        U8("damage_special_upgrade", weapon.DamageSpecialUpgrade);
        U8("defense_special_upgrade", weapon.DefenseSpecialUpgrade);
        U8("life_special_upgrade", weapon.LifeSpecialUpgrade);
        U8("musou_special_upgrade", weapon.MusouSpecialUpgrade);
        U8("temper_durability", weapon.TemperDurability);
        p.AddWithValue("is_locked", weapon.IsLocked);
        U8("element_type", weapon.ElementType);
        U8("element_level", weapon.ElementLevel);
        U8("elemental_special_upgrade_bars", weapon.ElementalSpecialUpgradeBars);
        U8("elemental_durability", weapon.ElementalDurability);
        U8("chi_level", weapon.ChiLevel);
        U8("chi_type", weapon.ChiType);
        U8("stored_chi_progress", weapon.StoredChiProgress);
        U8("reserved_c8", weapon.ReservedC8);
        U8("reserved_c9", weapon.ReservedC9);
        U8("reserved_c11", weapon.ReservedC11);
        // A copy id is owned by one character only; an id of another character's copy is refused, never moved.
        if (command.ExecuteNonQuery() != 1)
            throw new InvalidDataException($"Weapon-instance ID {weapon.Id} is owned by another character.");
    }

    private static int AllocateWeaponInstanceId(NpgsqlConnection connection, NpgsqlTransaction transaction)
    {
        using var command = new NpgsqlCommand("select nextval('weapon_instance_id_seq')", connection, transaction);
        return checked((int)(long)command.ExecuteScalar()!);
    }

    private static void DeleteWeapon(NpgsqlConnection connection, NpgsqlTransaction transaction, int characterId, int weaponId)
    {
        Touched(characterId);
        using var command = new NpgsqlCommand("delete from weapons where character_id = @c and id = @w", connection, transaction);
        command.Parameters.AddWithValue("c", characterId);
        command.Parameters.AddWithValue("w", weaponId);
        command.ExecuteNonQuery();
    }
}
