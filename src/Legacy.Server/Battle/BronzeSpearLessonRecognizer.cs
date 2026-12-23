using Legacy.Server.Domain;

namespace Legacy.Server.Battle;

internal sealed partial class BronzeSpearLessonRecognizer
{
    internal const string VerifiedClientSha256 =
        "68DBDC6AEBD5F02AA50DE0EC37C69DF0C5958FCA819F76CD4C0D43F047F1EB76";
    private const uint ActionValueMask = (1u << 17) - 1;
    private const uint ActionValueHalfRange = 1u << 16;
    private static readonly byte[][] ObservedSequences =
    [
        [150, 0],
        [240, 0],
        [150, 159, 0],
        [150, 151, 160, 205, 206, 211, 0],
        [150, 151, 152, 161, 0]
    ];

    private int _highestRevision;
    private ulong _lastOrdinal;
    private bool _armed;
    private TutorialLesson _lesson;
    private int _matched;
    private byte _previousFlags;
    private (byte Motion, byte Previous, byte Flags, uint Value)? _lastTransition;

    public BronzeSpearLessonRecognizer(string clientSha256, WeaponInstance weapon)
    {
        ArgumentNullException.ThrowIfNull(weapon);
        if (Legacy.Server.Configuration.ProgressionRules.Retail) { IsSupportedProfile = string.Equals(clientSha256, VerifiedClientSha256, StringComparison.OrdinalIgnoreCase) && weapon.CatalogId == 73 && !weapon.IsLocked; _retailChargeOne = RetailChargeOneOf(weapon); } else
        IsSupportedProfile = string.Equals(clientSha256, VerifiedClientSha256,
                StringComparison.OrdinalIgnoreCase) &&
            weapon.CatalogId == 73 && !weapon.IsLocked &&
            weapon.Emblem1Override == 0 && weapon.Emblem6Override == 0 &&
            weapon.EmblemModificationFlags == 0;
    }

    public bool IsSupportedProfile { get; }

    // Drain all accepted local actions in a batch under its original revision before arming the next prompt, even after a completion
    // disarms recognition.
    public bool Arm(int revision, TutorialLesson lesson, ulong observationWatermark)
    {
        if (!IsSupportedProfile || revision <= _highestRevision ||
            observationWatermark != _lastOrdinal || !Enum.IsDefined(lesson))
            return false;
        _highestRevision = revision;
        _lastOrdinal = observationWatermark;
        _lesson = lesson;
        _matched = 0;
        _armed = true;
        return true;
    }

    public void Disarm()
    {
        _armed = false;
        _matched = 0;
        // Keep high-water marks: an old action cannot be replayed into a later prompt simply by disarming and arming this attempt's
        // recognizer.
    }

    public bool Observe(int observedRevision, ulong observationOrdinal,
        ClientActionEvent action, out TutorialLesson completed)
    {
        completed = default;
        if (!IsSupportedProfile || action.Role != 0 || action.EventId is not (10 or 11 or 12) ||
            action.Flags > 15 || action.ActionValue > ActionValueMask ||
            observationOrdinal <= _lastOrdinal)
            return false;
        _lastOrdinal = observationOrdinal;

        var transition = (action.Motion, action.PreviousMotion, action.Flags, action.ActionValue);
        if (_lastTransition is { } previous)
        {
            // Phase/position/event-type updates do not start another action.
            if (previous == transition)
                return false;
            var advance = (action.ActionValue - previous.Value) & ActionValueMask;
            if (advance == 0 || advance >= ActionValueHalfRange)
            {
                _matched = 0;
                return false;
            }
        }
        _lastTransition = transition;
        if (!_armed || observedRevision != _highestRevision)
        {
            _matched = 0;
            return false;
        }

        if (_retailChargeOne is { } chargeOne && _lesson == TutorialLesson.Charge1) return ObserveRetailChargeOne(chargeOne, action, out completed);
        var pattern = ObservedSequences[(int)_lesson];
        if (_matched > 0 && action.Motion == pattern[_matched] &&
            action.PreviousMotion == pattern[_matched - 1] &&
            action.Flags == ((_previousFlags + 1) & 15))
        {
            _matched++;
            _previousFlags = action.Flags;
            if (_matched == pattern.Length)
            {
                completed = _lesson;
                Disarm();
                return true;
            }
            return false;
        }

        // Unexpected/interrupted transitions discard the partial combo.
        _matched = action.Motion == pattern[0] ? 1 : 0;
        _previousFlags = action.Flags;
        return false;
    }
}
