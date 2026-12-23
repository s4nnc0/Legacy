using System.Buffers.Binary;

namespace Legacy.Server.Battle.Scenario;

/// <summary>
/// The 02:06 of quest 546 ("Obtaining Items"): CAPF 713 holds no Instructor row (prototype 18 is only in 740), and its lines are the
/// Instructor's.
/// </summary>
internal static partial class QuestBattleCodec
{
    /// <summary>The bank's leader selector of the Instructor (model 2277, TutorialBattleBootstrapCodec).</summary>
    internal const ushort InstructorSelector = 278;

    /// <summary>The world's offset of prototype 2's leader selector (bank row 0, +2).</summary>
    internal const int ItemsSpeakerSelectorOffset = TutorialBattleBootstrapCodec.WorldNpcOverridesOffset +
        (QuestItemsCapf.InstructorPrototype - 2) * TutorialBattleBootstrapCodec.WorldNpcOverrideLength + 2;

    /// <summary>Prototype 2's leader selector in 546's world = the Instructor's; the line for the log.</summary>
    internal static string WriteItemsInstructor(Span<byte> world)
    {
        if (world.Length != TutorialBattleBootstrapCodec.WorldLength)
            throw new ArgumentException("The world is 0x571 bytes.", nameof(world));
        BinaryPrimitives.WriteUInt16BigEndian(world[ItemsSpeakerSelectorOffset..], InstructorSelector);
        return $"Quest 546: prototype 2 (CAPF 713's object 2, the speaker) on the Instructor's selector {InstructorSelector} (world 0x{ItemsSpeakerSelectorOffset:X3}).";
    }
}
