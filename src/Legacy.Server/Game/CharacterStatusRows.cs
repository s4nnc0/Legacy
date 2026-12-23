using Legacy.Server.Configuration;

namespace Legacy.Server.Game;

/// <summary><see cref="CharacterStatus"/> in the rows the client draws a player's rank from in a room and on the loading screen.</summary>
public static class CharacterStatusRows
{
    public const int RoomRowStatusOffset = 18;
    public const int RoomRowExtraOffset = 19;
    public const int BootstrapStatusOffset = 197;

    /// <summary>The rule's Status into a room row (wire 18).</summary>
    public static void WriteRoomRow(Span<byte> row) => row[RoomRowStatusOffset] = CharacterStatus.StatusOf(CharacterStatus.Rule);

    /// <summary>The rule's Status into a 02:06 participant record (record wire 197).</summary>
    public static void WriteBootstrapRecord(Span<byte> record) =>
        record[BootstrapStatusOffset] = CharacterStatus.StatusOf(CharacterStatus.Rule);

    /// <summary>The start line's text (written only when testing.characterStatus is not none).</summary>
    public static string StartLine(CharacterStatusTestingRule rule) =>
        $"Character Status rows: Status {CharacterStatus.StatusOf(rule)} ({CharacterStatus.NameOf(CharacterStatus.StatusOf(rule))}) " +
        "in room row wire 18 of every 080B, 6D03, 0809 and 080F/080C row (Mock, Melee, Quick Melee, Arena), of the Campaign room " +
        "and the Quest lobby, and in 02:06 record wire 197 (the loading screen); wire 19 stays 0.";
}
