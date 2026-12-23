using Legacy.Server.Domain;

namespace Legacy.Server.Battle;

/// <summary>
/// Charge Attack 1 (K from idle) of the Bronze Spear on the emblems the bootstrap carries (participant wire 284, see
/// <see cref="WeaponEmblems"/>).
/// </summary>
internal sealed partial class BronzeSpearLessonRecognizer
{
    /// <summary>Motion 240: row 90, Charge Attack 1 of Emblem 1 Thrust.</summary>
    internal const byte ThrustChargeOne = 240;

    internal const byte FirstChargeFollowUp = 250, LastChargeFollowUp = 255;

    private byte? _retailChargeOne;
    private byte _chargeMotion;

    /// <summary>Under retail the first motion of Charge Attack 1 on this copy (240 + Emblem 1); null otherwise.</summary>
    internal byte? RetailChargeOne => _retailChargeOne;

    /// <summary>
    /// The first motion of Charge Attack 1 the client plays for the copy's Emblem 1 (0 for a value outside 0..3, as it is sent).
    /// </summary>
    internal static byte RetailChargeOneOf(WeaponInstance copy) => (byte)(ThrustChargeOne + WeaponEmblems.Emblem1Of(copy));

    private bool ObserveRetailChargeOne(byte chargeOne, ClientActionEvent action, out TutorialLesson completed)
    {
        completed = default;
        if (_matched > 0 && action.PreviousMotion == _chargeMotion && action.Flags == ((_previousFlags + 1) & 15))
        {
            if (action.Motion == 0)
            {
                completed = TutorialLesson.Charge1;
                Disarm();
                return true;
            }
            if (action.Motion is >= FirstChargeFollowUp and <= LastChargeFollowUp)
            {
                _matched = Math.Min(_matched + 1, 8);
                _chargeMotion = action.Motion;
                _previousFlags = action.Flags;
                return false;
            }
        }
        _matched = action.Motion == chargeOne ? 1 : 0;
        _chargeMotion = action.Motion;
        _previousFlags = action.Flags;
        return false;
    }
}
