using System.Buffers.Binary;

namespace Legacy.Server.Battle.Scenario;

/// <summary>
/// The packets of a city quest battle (<see cref="Game.Scenario.CityQuestBattles"/>) whose places are above 255 CAPF units and whose player
/// is not object 3.
/// </summary>
internal static partial class QuestBattleCodec
{
    /// <summary>The largest CAPF coordinate event 29 carries (x / 10 in 7 bits, the reader's bound 0x4F).</summary>
    internal const int GroupPlaceMaximum = 0x4F * 10 + 9;

    /// <summary>The largest CAPF coordinate event 32 carries (x × 50 in 16 bits).</summary>
    internal const int ParticipantPlaceMaximum = ushort.MaxValue / WorldPerCapf;

    /// <summary>Event 32 for a participant at a 16-bit CAPF place; the bounds of <see cref="BuildParticipant"/> and the place's.</summary>
    internal static byte[] BuildParticipantAt(int sequence, byte slot, ushort authoredObject, ushort life, ushort x, ushort z, byte heading, byte role)
    {
        if (slot > 24 || authoredObject > 0x2FF || life is 0 or > TutorialStageCodec.InitialHealth || heading > 7 || role >= 128 ||
            x > ParticipantPlaceMaximum || z > ParticipantPlaceMaximum)
            throw new ArgumentOutOfRangeException(nameof(slot), "Event 32: slot 0..24, object up to 0x2FF, Life 1..1600, heading 0..7, role 0..127, x / z up to 1310.");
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
        var packet = new byte[7 + payload.Length];
        packet[0] = 0x65;
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(1), sequence);
        payload.CopyTo(packet, 7);
        return packet;
    }

    /// <summary>Event 29 of a group at a 16-bit CAPF place.</summary>
    internal static byte[] BuildGroupAt(int sequence, ushort authoredObject, ushort x, ushort z, byte heading, ReadOnlySpan<byte> subordinateRoles,
        byte leaderRole, ushort leaderHealth, ushort combinedHealth)
    {
        if (authoredObject >= 0x300 || heading > 7 || x > GroupPlaceMaximum || z > GroupPlaceMaximum)
            throw new ArgumentOutOfRangeException(nameof(authoredObject), "Event 29: object below 0x300, heading 0..7, x / z up to 799.");
        if (subordinateRoles.Length >= TutorialNpcGroupCodec.MaximumGroupSize || leaderRole is 0 or >= TutorialNpcGroupCodec.UnusedRole)
            throw new ArgumentOutOfRangeException(nameof(leaderRole));
        if (leaderHealth is 0 or > 1600 || combinedHealth > 5600 || combinedHealth < leaderHealth ||
            (subordinateRoles.IsEmpty && combinedHealth != leaderHealth) ||
            (!subordinateRoles.IsEmpty && combinedHealth - leaderHealth < subordinateRoles.Length))
            throw new ArgumentOutOfRangeException(nameof(combinedHealth));
        Span<bool> seen = stackalloc bool[128];
        seen.Clear();
        seen[leaderRole] = true;
        foreach (var role in subordinateRoles)
        {
            if (role is 0 or >= TutorialNpcGroupCodec.UnusedRole || seen[role])
                throw new ArgumentOutOfRangeException(nameof(subordinateRoles));
            seen[role] = true;
        }
        var packet = new byte[27];
        packet[0] = 0x65;
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(1), sequence);
        var cursor = 0;
        var payload = packet.AsSpan(7);
        Write(payload, ref cursor, 29, 7);
        Write(payload, ref cursor, authoredObject, 10);
        Write(payload, ref cursor, (uint)(x / 10), 7);
        Write(payload, ref cursor, (uint)(z / 10), 7);
        Write(payload, ref cursor, combinedHealth, 13);
        Write(payload, ref cursor, leaderHealth, 11);
        Write(payload, ref cursor, 0, 3);
        Write(payload, ref cursor, heading, 3);
        foreach (var role in subordinateRoles)
            Write(payload, ref cursor, role, 8);
        Write(payload, ref cursor, leaderRole, 8);
        for (var index = subordinateRoles.Length + 1; index < TutorialNpcGroupCodec.MaximumGroupSize; index++)
            Write(payload, ref cursor, TutorialNpcGroupCodec.UnusedRole, 8);
        return packet;
    }

    internal static byte[] BuildKnockoutCountOf(int sequence, ushort playerObject, ushort count)
    {
        if (playerObject >= 0x300 || count >= 1 << 14)
            throw new ArgumentOutOfRangeException(nameof(count), "Event 4: object below 0x300, a count of 14 bits.");
        var packet = new byte[7 + 8];
        packet[0] = 0x65;
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(1), sequence);
        var cursor = 0;
        var payload = packet.AsSpan(7);
        Write(payload, ref cursor, 4, 7);
        Write(payload, ref cursor, playerObject, 10);
        Write(payload, ref cursor, count, 14);
        return packet;
    }

    /// <summary>Event 17, a base's capture meter: base 0..19, arrows 0..8 (<see cref="BaseCaptureMeter.Arrows"/>).</summary>
    internal static byte[] BuildBaseMeter(int sequence, byte baseIndex, byte arrows)
    {
        if (baseIndex >= Game.CampaignMeleeLayouts.MaximumBases || arrows > BaseCaptureMeter.Arrows)
            throw new ArgumentOutOfRangeException(nameof(baseIndex), "Event 17: base 0..19, arrows 0..8.");
        var packet = new byte[7 + 4];
        packet[0] = 0x65;
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(1), sequence);
        var cursor = 0;
        var payload = packet.AsSpan(7);
        Write(payload, ref cursor, 17, 7);
        Write(payload, ref cursor, baseIndex, 5);
        Write(payload, ref cursor, arrows, 4);
        return packet;
    }

    /// <summary>Event 8, a Troops base's reserve.</summary>
    internal static byte[] BuildBaseReserve(int sequence, byte baseIndex, byte reserve)
    {
        if (baseIndex >= Game.CampaignMeleeLayouts.MaximumBases || reserve > 100)
            throw new ArgumentOutOfRangeException(nameof(baseIndex), "Event 8: base 0..19, reserve 0..100.");
        var packet = new byte[7 + 4];
        packet[0] = 0x65;
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(1), sequence);
        var cursor = 0;
        var payload = packet.AsSpan(7);
        Write(payload, ref cursor, 8, 7);
        Write(payload, ref cursor, baseIndex, 5);
        Write(payload, ref cursor, reserve, 7);
        return packet;
    }

    /// <summary>The world's pair 0 (the Instructor's row and name) as no pair: FFFF FFFF.</summary>
    internal static void WriteNoInstructorPair(Span<byte> world)
    {
        if (world.Length != TutorialBattleBootstrapCodec.WorldLength)
            throw new ArgumentException("The world is 0x571 bytes.", nameof(world));
        world.Slice(TutorialBattleBootstrapCodec.WorldModelNameOverridesOffset, 4).Fill(0xFF);
    }
}
