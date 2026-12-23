using System.Buffers.Binary;
using Legacy.Server.Domain;
using Legacy.Server.Game.Scenario;

namespace Legacy.Server.Battle.Scenario;

/// <summary>The packets of a quest battle of <see cref="QuestBattleTable"/> (mode 9) that differ from the First Battle's.</summary>
internal static partial class QuestBattleCodec
{
    internal const int ConfigurationOffset = CampaignBattleCodec.ConfigurationOffset;
    internal const int WorldOffset = CampaignBattleCodec.WorldOffset;
    internal const int ConfigurationRealmOffset = 31;
    internal const int WorldStageByte = 9;
    internal const int InstructorNamePair = TutorialBattleBootstrapCodec.WorldModelNameOverridesOffset + 2;

    /// <summary>The CAPF units of a place to the world units of event 32 (CAPF × 50: 573's player (125, 165) is (6250, 8250)).</summary>
    internal const int WorldPerCapf = 50;

    /// <summary>The 02:06 of <paramref name="battle"/> for the character's equipped weapon.</summary>
    internal static byte[] BuildBootstrap(int sequence, Character character, ClientWeaponDefinition weapon, QuestBattleTable.Row battle,
        WeaponInstance? equipped, int cityDraw = 1)
    {
        ArgumentNullException.ThrowIfNull(battle);
        var packet = TutorialBattleBootstrapCodec.Build(sequence, character, weapon);
        // The worn copy's Emblem 1 / Emblem 6 (participant wire 284 / 285) and temper record (world 0x12..0x1C), as in 573's 02:06.
        Diagnostics.ConsoleLog.Info(WeaponCopyBootstrap.Apply(packet, equipped, $"Quest {battle.Task}"));
        var configuration = packet.AsSpan(ConfigurationOffset, TutorialBattleBootstrapCodec.ConfigurationLength);
        configuration[TutorialBattleBootstrapCodec.ConfigurationMissionModeOffset] = TutorialBattleBootstrapCodec.FirstBattleMissionMode;
        configuration[TutorialBattleBootstrapCodec.ConfigurationStageSelectorOffset] = battle.Map;
        BinaryPrimitives.WriteUInt16BigEndian(configuration[TutorialBattleBootstrapCodec.ConfigurationTaskIdOffset..], battle.Task);
        configuration[ConfigurationRealmOffset] = 0;
        var world = packet.AsSpan(WorldOffset, TutorialBattleBootstrapCodec.WorldLength);
        BinaryPrimitives.WriteInt32BigEndian(world, battle.TimeLimitTicks);
        world[WorldStageByte] = 0;
        // testing.progression retail: a city quest has no Instructor row: pair 0 FFFF FFFF (QuestBattleCodec.City.cs).
        if (Legacy.Server.Configuration.ProgressionRules.Retail && CityQuestBattles.TryOf(battle, out _)) WriteNoInstructorPair(world); else
        BinaryPrimitives.WriteUInt16BigEndian(world[InstructorNamePair..], battle.InstructorName);
        GenericLieutenant.CopyTo(world[LieutenantRecordOffset..]);
        // testing.progression retail: NPC row 0's task-local name, world pair 1 (LeaderNamePair.cs; the task is written above).
        if (Legacy.Server.Configuration.ProgressionRules.Retail) Diagnostics.ConsoleLog.Info(LeaderNamePair.Apply(packet, $"Quest {battle.Task}"));
        // testing.progression retail: a city quest with officers (quest 7): their bank, name pairs for the draw and the teams' names
        // (QuestBattleCodec.CityEvent.cs).
        if (Legacy.Server.Configuration.ProgressionRules.Retail && CityQuestBattles.TryOf(battle, out _) && CityQuestCapf.TryLayout(battle.Task, out var cityLayout) &&
            cityLayout.Event is { } cityEvent) Diagnostics.ConsoleLog.Info(WriteCityEvent(world, cityEvent, cityDraw, battle));
        // testing.progression retail: 546's speaker (CAPF 713's object 2, prototype 2) on the Instructor's selector
        // (QuestBattleCodec.Items).
        if (Legacy.Server.Configuration.ProgressionRules.Retail && battle.Task == QuestBattleTable.Items.Task) Diagnostics.ConsoleLog.Info(WriteItemsInstructor(world));
        // testing.progression retail: the task's bases in the world 0x155 (545: base 0, owner 1, Wind, captains; QuestBattleBases.cs).
        if (Legacy.Server.Configuration.ProgressionRules.Retail && QuestBattleBases.Write(world, battle.Task) is { } bases) Diagnostics.ConsoleLog.Info($"Quest {battle.Task} {bases}");
        return packet;
    }

    /// <summary>The world's tail 0x552..0x570: the record of lieutenant slot 25.</summary>
    internal const int LieutenantRecordOffset = 0x552;

    /// <summary>Lieutenant slot 25's weapon in the world (wire 0x561..0x562, big-endian): the client's generic 0x3D.</summary>
    internal const int LieutenantWeaponOffset = 0x561;

    internal static ReadOnlySpan<byte> GenericLieutenant =>
    [
        0x00, 0x00, 0x00, 0x24, 0x5F, 0x00, 0x00, 0x01, 0x00, 0x06, 0x34, 0xB5, 0x58, 0x00, 0x00, 0x00,
        0x3D, 0x00, 0x00, 0x00, 0x8C, 0x8C, 0x3C, 0x28, 0x6E, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
    ];

    /// <summary>Event 22 of <paramref name="command"/> (0 notification, 65 objective) with a text of the task's table.</summary>
    internal static byte[] BuildText(int sequence, ushort command, ushort text, QuestBattleTable.Row battle)
    {
        if (text >= battle.TextCount)
            throw new ArgumentOutOfRangeException(nameof(text), $"Table {battle.TextTable} holds {battle.TextCount} texts.");
        if (command is not (0 or 65))
            throw new ArgumentOutOfRangeException(nameof(command));
        return Build22(sequence, command, [text]);
    }

    /// <summary>Event 22 command 66: the objective panel cleared.</summary>
    internal static byte[] BuildClearObjective(int sequence) => Build22(sequence, 66, []);

    /// <summary>Event 32's 12-bit field.</summary>
    internal const uint GroundHeight = 2048;

    /// <summary>Event 32's 9-bit field for a CAPF heading (0..7).</summary>
    internal static uint HeadingWire(byte heading) => (uint)(heading * 64 % 512);

    /// <summary>Event 32 for a participant of the battle.</summary>
    internal static byte[] BuildParticipant(int sequence, byte slot, ushort authoredObject, ushort life, byte x, byte z, byte heading, byte role)
    {
        if (slot > 24 || authoredObject > 0x2FF || life is 0 or > TutorialStageCodec.InitialHealth || heading > 7 || role >= 128)
            throw new ArgumentOutOfRangeException(nameof(slot), "Event 32: slot 0..24, object up to 0x2FF, Life 1..1600, heading 0..7, role 0..127.");
        var payload = new byte[16];
        var cursor = 0;
        Write(payload, ref cursor, 32, 7);
        Write(payload, ref cursor, slot, 5);
        Write(payload, ref cursor, authoredObject, 10);
        Write(payload, ref cursor, 1, 1);
        Write(payload, ref cursor, life, 11);
        Write(payload, ref cursor, (uint)(x * WorldPerCapf), 16);
        Write(payload, ref cursor, GroundHeight, 12);
        Write(payload, ref cursor, (uint)(z * WorldPerCapf), 16);
        Write(payload, ref cursor, HeadingWire(heading), 9);
        Write(payload, ref cursor, 0, 4);
        Write(payload, ref cursor, 0, 8);
        Write(payload, ref cursor, 50, 8);
        Write(payload, ref cursor, role, 7);
        // The 7-bit terminator and the padding stay 0.
        var packet = new byte[7 + payload.Length];
        packet[0] = 0x65;
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(1), sequence);
        payload.CopyTo(packet, 7);
        return packet;
    }

    private static byte[] Build22(int sequence, ushort command, ReadOnlySpan<ushort> arguments)
    {
        var packet = new byte[27];
        packet[0] = 0x65;
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(1), sequence);
        var cursor = 0;
        var payload = packet.AsSpan(7);
        Write(payload, ref cursor, 22, 7);
        Write(payload, ref cursor, command, 16);
        for (var index = 0; index < 8; index++)
            Write(payload, ref cursor, index < arguments.Length ? arguments[index] : 0u, 16);
        return packet;
    }

    private static void Write(Span<byte> bytes, ref int cursor, uint value, int count)
    {
        for (var bit = 0; bit < count; bit++, cursor++)
            if (((value >> bit) & 1) != 0)
                bytes[cursor >> 3] |= (byte)(1 << (cursor & 7));
    }
}
