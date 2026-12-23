using System.Buffers.Binary;
using Legacy.Server.Game.Scenario;

namespace Legacy.Server.Battle;

internal static class TutorialRetailRuler
{
    /// <summary>Selector 68: model 16, Sun Quan (the world without scenario 10).</summary>
    internal const ushort SunQuanSelector = 68;

    /// <summary>Prototype 10 (authored object 2, the ruler).</summary>
    internal const int RulerPrototype = 10;

    /// <summary>The world's offset of prototype 10's model selector: 0x1D7 + (10 − 2) × 14 + 2 = 0x249.</summary>
    internal const int SelectorOffset = TutorialBattleBootstrapCodec.WorldNpcOverridesOffset +
        (RulerPrototype - 2) * TutorialBattleBootstrapCodec.WorldNpcOverrideLength + 2;

    internal const ushort FirstForcelessSelector = 52, LastForcelessSelector = 111;

    /// <summary>The selector of prototype 10 for a player of <paramref name="force"/>.</summary>
    internal static ushort SelectorOf(byte force) =>
        ScenarioTen.TryRulerSelector(force, out var selector) &&
        selector is >= FirstForcelessSelector and <= LastForcelessSelector ? selector : SunQuanSelector;

    internal static byte[] Personalize(byte[] world, byte force)
    {
        ArgumentNullException.ThrowIfNull(world);
        if (world.Length != TutorialBattleBootstrapCodec.WorldLength)
            throw new ArgumentException("The First Battle world is 0x571 bytes.", nameof(world));
        BinaryPrimitives.WriteUInt16BigEndian(world.AsSpan(SelectorOffset), SelectorOf(force));
        return world;
    }
}
