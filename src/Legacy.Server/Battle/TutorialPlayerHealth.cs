namespace Legacy.Server.Battle;

internal static class TutorialPlayerHealth
{
    internal const ushort NativeMaximum = 160;

    internal static ushort ToWire(byte role, ushort normalizedHealth)
    {
        if (role >= 128 || normalizedHealth > TutorialStageCodec.InitialHealth)
            throw new ArgumentOutOfRangeException(nameof(normalizedHealth));
        if (role != TutorialStageCodec.PlayerRole) return normalizedHealth;
        return checked((ushort)((normalizedHealth * NativeMaximum +
            TutorialStageCodec.InitialHealth - 1) / TutorialStageCodec.InitialHealth));
    }
}
