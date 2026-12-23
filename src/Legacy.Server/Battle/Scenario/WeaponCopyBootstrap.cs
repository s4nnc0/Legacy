using System.Buffers.Binary;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;

namespace Legacy.Server.Battle.Scenario;

internal static class WeaponCopyBootstrap
{
    /// <summary>The participant record of the player (slot 0) in the packet: 33 bytes of head, then its u16 length.</summary>
    internal const int ParticipantAt = ArenaBattleCodec.FirstRecordOffset;

    internal const int Emblem1At = ParticipantAt + WeaponEmblems.Emblem1Offset, Emblem6At = ParticipantAt + WeaponEmblems.Emblem6Offset;

    /// <summary>World 0x12: the eleven temper bytes of slot 0, after its weapon id at world 0x10.</summary>
    internal const int TemperAt = CampaignBattleCodec.WorldOffset + 0x10 + 2;

    /// <summary>Participant wire 271..272: the weapon's catalog id (big-endian).</summary>
    internal const int WeaponAt = ParticipantAt + 271;

    /// <summary>
    /// The copy the character wears (<see cref="Character.EquippedWeaponInstanceId"/>), the one the lessons' recognizer takes; none when
    /// absent or not unique.
    /// </summary>
    internal static WeaponInstance? EquippedCopy(Character character)
    {
        ArgumentNullException.ThrowIfNull(character);
        WeaponInstance? found = null;
        foreach (var item in character.Weapons)
        {
            if (item.Id != character.EquippedWeaponInstanceId)
                continue;
            if (found is not null)
                return null;
            found = item;
        }
        return found;
    }

    internal static string Apply(Span<byte> bootstrap, WeaponInstance? copy, string where)
    {
        if (bootstrap.Length != TutorialBattleBootstrapCodec.PacketLength)
            throw new ArgumentException("The 02:06 of the First Battle's shape is 1917 bytes.", nameof(bootstrap));
        var weapon = BinaryPrimitives.ReadUInt16BigEndian(bootstrap[WeaponAt..]);
        if (copy is not null && copy.CatalogId != weapon)
        {
            ConsoleLog.Warning($"{where}: the worn copy {copy.Id} is catalog {copy.CatalogId}, the 02:06 weapon {weapon}; its emblems and temper are not sent.");
            copy = null;
        }
        else if (copy is null)
            ConsoleLog.Warning($"{where}: no worn weapon copy; the 02:06 carries Emblem 1 and Emblem 6 Thrust and a zero temper record.");
        bootstrap[Emblem1At] = WeaponEmblems.Emblem1Of(copy);
        bootstrap[Emblem6At] = WeaponEmblems.Emblem6Of(copy);
        // The copy's own gains (its upgrade values and Increase deltas), capacity and levels.
        var temper = copy is null ? default : WeaponTemperRecord.From(copy);
        temper.WriteTo(bootstrap.Slice(TemperAt, WeaponTemperRecord.Length));
        return $"{where}: the 02:06 carries the worn copy {copy?.Id ?? 0}: Emblem 1 {WeaponEmblems.NameOf(bootstrap[Emblem1At])}, " +
            $"Emblem 6 {WeaponEmblems.NameOf(bootstrap[Emblem6At])}, temper record {Convert.ToHexString(temper.ToArray())}.";
    }
}
