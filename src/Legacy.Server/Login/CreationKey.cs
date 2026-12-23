using System.Buffers.Binary;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Login;

public static class CreationKey
{
    private static CreationKeyTestingRule _rule = CreationKeyTestingRule.Zero;

    public static CreationKeyTestingRule Rule => _rule;

    /// <summary>The first test of the hooks: false under zero.</summary>
    public static bool ByCharacterId => _rule == CreationKeyTestingRule.CharacterId;

    public static void Use(CreationKeyTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.creationKey must be zero or characterId; the configuration gives {rule:D}.");
        _rule = rule;
    }

    /// <summary>
    /// Under characterId, before 0x0209 is read: <paramref name="unread"/> is the request after its sequence, the character id and the key.
    /// </summary>
    public static void NoteSelection(long connectionId, int accountId, ReadOnlySpan<byte> unread)
    {
        if (unread.Length < 8)
            return;
        var characterId = BinaryPrimitives.ReadInt32BigEndian(unread);
        var key = BinaryPrimitives.ReadInt32BigEndian(unread[4..]);
        if (key == characterId)
            ConsoleLog.Info(SelectionLine(connectionId, accountId, characterId, key));
        else
            ConsoleLog.Warning(SelectionLine(connectionId, accountId, characterId, key));
    }

    public static string SelectionLine(long connectionId, int accountId, int characterId, int key) =>
        key == characterId
            ? $"Login[{connectionId}] 0x0209 selection key 0x{key:X8} is character {characterId} (Account: {accountId}): the 03:01 key " +
              "came back; the client finds its own record wire 119 in every PvP 02:06."
            : $"Login[{connectionId}] 0x0209 selection key 0x{key:X8} is not character {characterId} (Account: {accountId}): the client " +
              $"looks for 0x{key:X8} in record wire 119 of every PvP 02:06 and, with no record carrying it, is participant 0 " +
              "there (the camera of participant 0, 02:03 names 0) until the character is selected again through 0x0201.";

    public static string ParticipantWarning(long connectionId, Guid matchId, int index, int seat) =>
        $"Battle[{connectionId}] Arena match {matchId}: 02:03 names participant {index}, the seat is {seat}; ignored. " +
        (index == 0
            ? "the client found its selection key in no record wire 119 " +
              "or in participant 0's"
            : $"its participant is {index}: the client found its selection key in participant {index}'s record wire 119") +
        $"; the client shows participant {index}'s camera, its 02:04 marks participant {index}'s loading row Ready " +
        $" and its loading portraits face by participant {index}'s team.";

    /// <summary>The start line's text.</summary>
    public static string StartLine() =>
        $"03:01 creation key: {_rule} (" + (ByCharacterId
            ? "the fourth u32 of a successful 03:01 is the created character's id, as its second u32 in 02:07 and its record wire 119 " +
              "in 02:06: a character entered through 0x0209 finds itself in a PvP battle; one 0x0209 line per entry, a warning when " +
              "the key the client sends is not the id"
            : "the fourth u32 of a successful 03:01 is 0: a character entered through 0x0209 right after its creation is participant 0 " +
              "in every PvP battle (the camera of participant 0, 02:03 names 0) until it is selected again through 0x0201") + ").";
}
