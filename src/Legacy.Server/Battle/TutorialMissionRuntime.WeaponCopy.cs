namespace Legacy.Server.Battle;

internal sealed partial class TutorialMissionRuntime
{
    /// <summary>
    /// Under retail the first motion of Charge Attack 1 the lessons wait for on this attempt's copy (240 + Emblem 1); null otherwise.
    /// </summary>
    internal byte? RetailChargeOne => _recognizer.RetailChargeOne;
}
