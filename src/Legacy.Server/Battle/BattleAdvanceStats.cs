namespace Legacy.Server.Battle;

/// <summary>What a running Advanced Upgrade does to its participant's stats.</summary>
public static class BattleAdvanceStats
{
    public const byte Aggression = 19, StrongGuard = 26, Obliterate = 28, Majesty = 33, Sacrifice = 37;

    /// <summary>The Glaive / Long Fork line's advance (Defense ×2) and the Fanged Club / Snake Sword line's (Attack ×2).</summary>
    public const byte DefenseTwice = 38, AttackTwice = 42;

    public const int SacrificeLoss = 30;

    /// <summary>What another participant's Sacrifice gives its side's Attack and Defense.</summary>
    public const int SacrificeAllyGain = 30;

    /// <summary>The running advance's type, or 0 when none counts (no timer, or a Spirit or Soul special item).</summary>
    public static byte InForce(bool running, byte type, ushort specialItem) =>
        running && !BattleItemElements.IsSpiritOrSoul(specialItem) ? type : (byte)0;

    /// <summary>Majesty's factor in ten-thousandths: min((Life + 350) × 25, 20000).</summary>
    public static int MajestyPermyriad(int life) => Math.Min((life + 350) * 25, 20000);

    public static int Attack(int attack, byte type, int life, bool sacrificeExempt) => type switch
    {
        AttackTwice => attack * 2,
        Aggression => attack * 3,
        Majesty => attack * MajestyPermyriad(life) / 10000,
        Sacrifice when !sacrificeExempt => Math.Max(1, attack - SacrificeLoss),
        _ => attack,
    };

    public static int Defense(int defense, byte type, int life, bool sacrificeExempt) => type switch
    {
        StrongGuard => defense * 3,
        Majesty => defense * MajestyPermyriad(life) / 10000,
        Sacrifice when !sacrificeExempt => Math.Max(1, defense - SacrificeLoss),
        DefenseTwice => defense * 2,
        _ => defense,
    };

    public static int Damage(int damage, byte type, int life) => type switch
    {
        Obliterate => damage * 3,
        Majesty => damage * MajestyPermyriad(life) / 10000,
        _ => damage,
    };

    /// <summary>Mode 0x15, melee type 9 or Campaign type 9 keep Sacrifice's −30 away.</summary>
    public static bool SacrificeExempt(byte mode, byte meleeType, byte campaignType) =>
        mode == 0x15 || meleeType == 9 || campaignType == 9;
}
