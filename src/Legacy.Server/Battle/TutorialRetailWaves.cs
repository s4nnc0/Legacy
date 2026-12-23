using System.Buffers.Binary;

namespace Legacy.Server.Battle;

/// <summary>
/// What a retail cue of the First Battle does when its time comes (<see cref="TutorialMissionRuntime"/> sends it as a spawn cue whose text
/// is this code).
/// </summary>
internal enum TutorialRetailAction : ushort
{
    /// <summary>Group I of the opening takes the field.</summary>
    OpeningOne = 1,

    /// <summary>The ruler's lines of leaving start without group I cleared (the time after group I appeared ran out).</summary>
    RulerDeparts = 2,

    /// <summary>The ruler has left (his role is released) and group II of the opening takes the field (with #11).</summary>
    RulerLeavesOpeningTwo = 3,

    /// <summary>The opening's survivors withdraw (their roles are released) and the lessons start.</summary>
    Retreat = 4,

    /// <summary>The first wave takes the field (with the messenger's #38).</summary>
    WaveOne = 5,

    /// <summary>The second wave takes the field.</summary>
    WaveTwo = 6,

    /// <summary>The enemy unit captain, his four guards and two squads take the field.</summary>
    Captain = 7,

    /// <summary>The ruler is back on the field (re-armed and bound again) before #97 names him.</summary>
    RulerReturns = 8,

    /// <summary>
    /// The end moment after the enemy unit captain's fall (<see cref="TutorialRetailWaves.CaptainEndAt"/>): every enemy role still on the
    /// client's records leaves the field, before #98.
    /// </summary>
    CaptainFallen = 9,

    /// <summary>The key line of the lesson that still waits, once, as a notification; nothing once the lesson is done.</summary>
    LessonKey = 10,
}

/// <summary>The waves of the First Battle (task 573) under <see cref="Configuration.ProgressionTestingRule.Retail"/>.</summary>
internal static class TutorialRetailWaves
{
    /// <summary>Group I of the opening: ten squads.</summary>
    internal static readonly ushort[] OpeningOne = [267, 268, 269, 270, 271, 272, 273, 274, 275, 276];

    /// <summary>Group II of the opening: seven squads.</summary>
    internal static readonly ushort[] OpeningTwo = [277, 278, 279, 280, 281, 282, 283];

    /// <summary>The first wave: ten squads.</summary>
    internal static readonly ushort[] WaveOne = [284, 285, 286, 287, 288, 289, 290, 291, 292, 293];

    internal static readonly ushort[] WaveTwo = [294, 295, 296, 298, 299, 300, 267, 268, 269, 270, 271, 272, 273, 274, 275, 276, 277, 278, 279];

    /// <summary>
    /// The captain's phase: the enemy unit captain (object 297, prototype 30) with the four guards of his group and two squads beside his
    /// place (115, 115) and (135, 115).
    /// </summary>
    internal static readonly ushort[] CaptainPhase = [TutorialStageCodec.CaptainObjectId, 274, 275];

    /// <summary>
    /// The members of every squad and of the captain's group (prototypes 181..183 and 30: group size 5); the leader is member 0.
    /// </summary>
    internal const int Members = 5;

    /// <summary>Every body of the attempt: 245.</summary>
    internal static readonly int Bodies =
        (OpeningOne.Length + OpeningTwo.Length + WaveOne.Length + WaveTwo.Length + CaptainPhase.Length) * Members;

    /// <summary>The largest K.O. count the attempt can reach.</summary>
    internal static ushort KnockoutMaximum => checked((ushort)Bodies);

    /// <summary>The roles of the enemies: 1..125 (0 is the player, 126 the ruler, 127 the Instructor).</summary>
    internal const byte FirstEnemyRole = 1, LastEnemyRole = 125;

    /// <summary>The ruler's authored object and role.</summary>
    internal const ushort RulerObject = 2;

    /// <summary>The pause from the last body of a phase to the next step.</summary>
    internal static readonly TimeSpan Turn = TimeSpan.FromSeconds(3);

    /// <summary>When group I is not cleared, the ruler's lines of leaving start this long after it appeared.</summary>
    internal static readonly TimeSpan RulerWait = TimeSpan.FromSeconds(30);

    /// <summary>The enemy withdraws this long after #13 when group II still stands.</summary>
    internal static readonly TimeSpan RetreatWait = TimeSpan.FromSeconds(30);

    internal static readonly TimeSpan MusouLessonWait = TimeSpan.FromSeconds(22);

    internal const ushort PerformText = 106;

    internal static readonly TimeSpan LessonKeyWait = TimeSpan.FromSeconds(8);

    /// <summary>
    /// The least time from the captain's fall to the end moment (<see cref="CaptainEndAt"/>): his body falls and lies, his companions stand
    /// until then.
    /// </summary>
    internal static readonly TimeSpan CaptainEndWait = TimeSpan.FromSeconds(2.0);

    internal static readonly TimeSpan CaptainEndLineWait = TimeSpan.FromSeconds(0.5);

    internal static TimeSpan CaptainEndAt(TimeSpan fall)
    {
        var earliest = fall + CaptainEndWait;
        var seconds = (earliest.Ticks + TimeSpan.TicksPerSecond - 1) / TimeSpan.TicksPerSecond;
        return TimeSpan.FromTicks(seconds * TimeSpan.TicksPerSecond);
    }

    /// <summary>The enemies' team: the bodies of CAPF entry 740 that fight the player.</summary>
    internal const byte EnemyTeam = 1;

    /// <summary>Event 22 command 89.</summary>
    internal const ushort MoraleCommand = 89;

    /// <summary>
    /// The enemies' morale from the first field of the attempt to the captain's phase: 0, a third of every body's maximum
    /// (<see cref="MaximumAt"/>).
    /// </summary>
    internal const byte OpeningMorale = 0;

    /// <summary>The enemies' morale in the captain's phase: 2, ×1.</summary>
    internal const byte CaptainMorale = 2;

    /// <summary>The morale a team holds before any command 89: the client's team reset.</summary>
    internal const byte ResetMorale = 2;

    /// <summary>
    /// A soldier squad's leader's own maximum: the base Life of the prototypes 181..183 (LoadData/0002/00000004.bin, 130); a member's is ⌊3
    /// × 130 / 4⌋ = 97 (<see cref="TutorialOpeningSquads.SubordinateHealth"/>).
    /// </summary>
    internal const ushort SoldierLeaderMaximum = 130;

    internal static int MaximumAt(byte morale, int maximum)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maximum);
        var shown = morale switch { 0 => maximum / 3, 1 => 2 * maximum / 3, 3 or 4 => 3 * maximum / 2, 5 or 6 => 2 * maximum, _ => maximum };
        return Math.Min(shown, 0x640);
    }

    /// <summary>Event 22 command 89: argument 0 the team, argument 1 the morale.</summary>
    internal static byte[] BuildMorale(int sequence, byte team, byte morale)
    {
        if (team > 2)
            throw new ArgumentOutOfRangeException(nameof(team), "The client has team records 0..2.");
        if (morale > 6)
            throw new ArgumentOutOfRangeException(nameof(morale), "The client knows the morale values 0..6.");
        var packet = new byte[27];
        packet[0] = 0x65;
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(1), sequence);
        var cursor = 0;
        foreach (var (value, bits) in new (uint Value, int Bits)[] { (22, 7), (MoraleCommand, 16), (team, 16), (morale, 16) })
            for (var bit = 0; bit < bits; bit++, cursor++)
                if (((value >> bit) & 1) != 0)
                    packet[7 + (cursor >> 3)] |= (byte)(1 << (cursor & 7));
        // Six zero arguments, the zero terminator and the padding stay 0.
        return packet;
    }

    /// <summary>The mission of the attempt.</summary>
    internal static TutorialMissionDefinition Definition() => new(
        [Wave(OpeningOne.Concat(OpeningTwo))],
        [Wave(WaveOne), Wave(WaveTwo)],
        Wave(CaptainPhase));

    private static TutorialWaveDefinition Wave(IEnumerable<ushort> objects) =>
        new(objects.SelectMany(item => Enumerable.Range(0, Members).Select(member => new TutorialEnemyIdentity(item, checked((byte)member)))).ToArray());

    /// <summary>Event 33: the client releases the role's record; a free record is skipped.</summary>
    internal static byte[] BuildRelease(int sequence, byte role)
    {
        if (role is 0 or > 127)
            throw new ArgumentOutOfRangeException(nameof(role), "Role 0 is the player; the client has records 0..127.");
        return Build(sequence, [(33, 7), (role, 7)]);
    }

    /// <summary>Event 15: the object's group record is re-armed before it takes the field again.</summary>
    internal static byte[] BuildRearm(int sequence, ushort authoredObject)
    {
        if (authoredObject >= 0x300)
            throw new ArgumentOutOfRangeException(nameof(authoredObject), "Authored objects above 0x2FF have no group record.");
        return Build(sequence, [(15, 7), (authoredObject, 10), (0, 3)]);
    }

    private static byte[] Build(int sequence, ReadOnlySpan<(uint Value, int Bits)> fields)
    {
        var packet = new byte[11];
        packet[0] = 0x65;
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(1), sequence);
        var cursor = 0;
        foreach (var (value, bits) in fields)
            for (var bit = 0; bit < bits; bit++, cursor++)
                if (((value >> bit) & 1) != 0)
                    packet[7 + (cursor >> 3)] |= (byte)(1 << (cursor & 7));
        // The 7-bit terminator and the padding stay 0.
        return packet;
    }
}
