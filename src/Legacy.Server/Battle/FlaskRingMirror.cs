namespace Legacy.Server.Battle;

/// <summary>What the client knows when it resolves a ring position.</summary>
public readonly record struct FlaskRingState(
    int Layout,
    int Flasks,
    int Colour,
    int ComboLevel,
    WeaponTemperRecord Temper,
    byte Mode,
    byte MeleeType = 0,
    byte CampaignType = 0,
    uint ConfigurationFlags = 0,
    ushort SpecialItem = 0,
    byte AdvanceSelector = FlaskRingMirror.AdvanceSelectorUnset,
    bool Class21AdvanceRunning = false);

public static class FlaskRingMirror
{
    public const byte AdvanceSelectorUnset = 0x1A;

    /// <summary>The raw advanced type of weapon class 21.</summary>
    public const byte ClassTwentyOneAdvance = 0x23;

    /// <summary>Configuration flag 0x20: every special item is off.</summary>
    public const uint SpecialItemsOff = 0x20;

    public const byte UnknownPosition = 1;
    public const byte ComboUpgrade = 7;
    public const byte ItemAdvance = 9;
    public const byte LevelledUpgrade = 5;

    public static byte TypeAt(int position, in FlaskRingState state)
    {
        var raw = CampaignFlaskRing.RawType(state.Layout, position);
        var type = raw;
        if (state.ComboLevel >= 3 &&
            (raw == ClassTwentyOneAdvance || raw is >= 15 and <= 50 && state.Class21AdvanceRunning))
            type = (byte)(15 + (state.AdvanceSelector < AdvanceSelectorUnset ? state.AdvanceSelector : 0));
        switch (type)
        {
            case >= 10 and <= 14:
                if (state.Temper.CapOf((TemperStat)type) > 0)
                    return type;
                return FlaskColour(position, state);
            case LevelledUpgrade:
                return state.Mode is 0x11 or 0x14 or 0x15 || state.MeleeType == 9 || state.CampaignType == 9
                    ? FlaskColour(position, state)
                    : type;
            case >= 15 and <= 62:
                if (state.ComboLevel < 3)
                    return ComboUpgrade;
                if (BattleItemElements.IsSpiritOrSoul(state.SpecialItem) && (state.ConfigurationFlags & SpecialItemsOff) == 0)
                    return ItemAdvance;
                return type;
            default:
                return type;
        }
    }

    /// <summary>The type the Flask Upgrade key asks for: the position the flask count points at.</summary>
    public static byte TypeAtCount(in FlaskRingState state) => TypeAt(state.Flasks, state);

    private static byte FlaskColour(int position, in FlaskRingState state) =>
        position != state.Flasks ? UnknownPosition : (byte)(2 + state.Colour);

    /// <summary>
    /// The stat levels a battle starts with: in modes 0x10 and 0x11 every stat is raised while below its cap and below 5; in mode 0x15,
    /// melee type 9 or Campaign type 9 three passes.
    /// </summary>
    public static int StartingLevel(byte cap, byte mode, byte meleeType, byte campaignType)
    {
        var passes = 0;
        if (mode is 0x10 or 0x11)
            passes += WeaponTemperRecord.MaximumLevel;
        if (mode == 0x15 || meleeType == 9 || campaignType == 9)
            passes += 3;
        return Math.Min(Math.Min((int)cap, WeaponTemperRecord.MaximumLevel), passes);
    }

    /// <summary>True when the client refuses a stat level.</summary>
    public static bool RefusesLevel(byte cap, int level) => level >= cap || level >= WeaponTemperRecord.MaximumLevel;

    public static int LevelAfterWithdrawal(int level, byte retreatPowerup) => retreatPowerup switch
    {
        0 => 0,
        2 => level > 3 ? level - 1 : level,
        _ => level,
    };
}
