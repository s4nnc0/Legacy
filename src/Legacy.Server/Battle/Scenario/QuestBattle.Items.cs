using System.Buffers.Binary;
using System.Collections.Concurrent;
using Legacy.Server.Game.Scenario;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle.Scenario;

/// <summary>
/// The items a QUEST room's Battle Preparations chose (C2S 080C, <see cref="Game.Scenario.QuestRoomPreparation"/>) carried to its battle.
/// </summary>
internal static partial class QuestBattle
{
    /// <summary>The items of a room's choice: the special item (0: none) and the support item (0: none).</summary>
    internal readonly record struct ItemPick(ushort Special, ushort Support)
    {
        public static readonly ItemPick None = new(0, 0);
    }

    private static readonly ConcurrentDictionary<int, (int Room, long Generation, ItemPick Pick)> Picks = new();

    /// <summary>
    /// The battle of the room with the room's chosen items (the Confirm of a room whose Battle Preparations took an 080C).
    /// </summary>
    internal static void Arm(BattleAdmission admission, QuestBattleTable.Row battle, ItemPick pick)
    {
        if (!IsItem(pick.Special) || !IsItem(pick.Support))
            throw new ArgumentOutOfRangeException(nameof(pick), "An item id of a battle record is at most 0x3A8.");
        Arm(admission, battle);
        if (pick == ItemPick.None)
            return;
        Picks[admission.CharacterId] = (admission.RoomId, admission.Generation, pick);
    }

    /// <summary>The items armed with exactly this admission (character, room and generation), taken once; none otherwise.</summary>
    private static ItemPick TakePick(BattleAdmission admission, QuestBattleTable.Row battle)
    {
        if (!Picks.TryRemove(admission.CharacterId, out var armed))
            return ItemPick.None;
        if (armed.Room != admission.RoomId || armed.Generation != admission.Generation)
            return ItemPick.None;
        ConsoleLog.Info($"Quest {battle.Task} battle (retail): the room's items, special {armed.Pick.Special}, support {armed.Pick.Support}.");
        return armed.Pick;
    }

    private static bool IsItem(ushort id) => id <= BattleItemElements.HighestItem;
}

internal static partial class QuestBattleCodec
{
    /// <summary>The player's participant record in 02:06: after the head (33 bytes) and its u16 length.</summary>
    internal const int ParticipantOffset = 35;

    /// <summary>The special item of the player's record (participant wire 20, u16 big-endian).</summary>
    internal const int SpecialItemAt = ParticipantOffset + ArenaBattleCodec.RecordSpecialItemOffset;

    /// <summary>Writes <paramref name="special"/> into the player's record of a quest 02:06; 0 leaves the record as built.</summary>
    internal static void WriteSpecialItem(byte[] bootstrap, ushort special)
    {
        ArgumentNullException.ThrowIfNull(bootstrap);
        if (bootstrap.Length != TutorialBattleBootstrapCodec.PacketLength)
            throw new ArgumentException("Not a quest battle's 02:06.", nameof(bootstrap));
        if (special > BattleItemElements.HighestItem)
            throw new ArgumentOutOfRangeException(nameof(special), "A special item id is at most 0x3A8.");
        if (special != 0)
            BinaryPrimitives.WriteUInt16BigEndian(bootstrap.AsSpan(SpecialItemAt), special);
    }

    /// <summary>The special item of the player's record of a 02:06.</summary>
    internal static ushort SpecialItemOf(ReadOnlySpan<byte> bootstrap) =>
        bootstrap.Length == TutorialBattleBootstrapCodec.PacketLength ? BinaryPrimitives.ReadUInt16BigEndian(bootstrap[SpecialItemAt..]) : (ushort)0;

    /// <summary>Whether the 02:06's configuration leaves the special items on (wire 36 without bit 0x20, "Equipped Items").</summary>
    internal static bool SpecialEffectsOn(ReadOnlySpan<byte> bootstrap) =>
        bootstrap.Length == TutorialBattleBootstrapCodec.PacketLength &&
        RetailItemEffects.SpecialEffectsOn(bootstrap[ConfigurationOffset + RetailItemEffects.EquippedItemsWire]);
}
