using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

/// <summary>The rules and the numbers of the lieutenants' skills that need the server's events.</summary>
public static class LieutenantBuffs
{
    /// <summary>The slow a Lethargy cast adds: 450 ticks, 7.5 s at 60 a second.</summary>
    public const int LethargyTicks = 450;

    /// <summary>The factor of Assist on the urns, Protect and the Elixirs.</summary>
    public const int AssistRecovery = 2;

    /// <summary>The one step Vision adds to the search range and Stealth takes from it, 10 units on the client.</summary>
    public const int SearchStep = 1;

    /// <summary>Iron Wall raises the armor by 1.</summary>
    public const int IronWallArmor = 1;

    /// <summary>Tiger Fur, the client's armor floor 1, and Sacred Tortoise, its floor 2.</summary>
    public const ushort TigerFur = 36, SacredTortoise = 37;

    /// <summary>
    /// The Advanced Upgrade type 24, Steadfastness: the client raises its armor by 3 itself and takes it back at the end.
    /// </summary>
    public const byte Steadfastness = 24;
    public const int SteadfastArmor = 3;

    /// <summary>Hyper armor: every armor bit set (level 5).</summary>
    public const uint HyperArmor = 5;

    /// <summary>The time after a Steadfastness ends on the server in which no armor of the player is sent.</summary>
    public static readonly TimeSpan SteadfastEndWait = TimeSpan.FromSeconds(2);

    /// <summary>The lines of the buffs a match writes at most (queued, written after the match lock).</summary>
    public const int TraceLines = 120;

    private static LieutenantBuffsTestingRule _rule = LieutenantBuffsTestingRule.Off;
    private static LieutenantArmorTestingRule _armorRule = LieutenantArmorTestingRule.Off;

    /// <summary>The rule of every match started afterwards (testing.lieutenantBuffs, set once at start).</summary>
    public static LieutenantBuffsTestingRule Rule => _rule;

    /// <summary>The rule of every match started afterwards (testing.lieutenantArmor, set once at start).</summary>
    public static LieutenantArmorTestingRule ArmorRule => _armorRule;

    public static void Use(LieutenantBuffsTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.lieutenantBuffs must be off, wire or withdraw; the configuration gives {rule:D}.");
        _rule = rule;
    }

    public static void Use(LieutenantArmorTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.lieutenantArmor must be off or hyper; the configuration gives {rule:D}.");
        _armorRule = rule;
    }

    /// <summary>The armor a special item gives by itself: Tiger Fur 1, Sacred Tortoise 2, an item made of one as it.</summary>
    public static int ItemArmor(ushort item) =>
        BattleItemElements.Has(item, TigerFur) ? 1 : BattleItemElements.Has(item, SacredTortoise) ? 2 : 0;

    public static uint PlayerArmor(bool ironWall, int itemArmor, bool steadfast)
    {
        var armor = (ironWall ? IronWallArmor : 0) + (ironWall || steadfast ? itemArmor : 0) + (steadfast ? SteadfastArmor : 0);
        return Math.Min(ArenaBattleCodec.ArmorMaximum, (uint)armor);
    }

    /// <summary>The start line of testing.lieutenantBuffs.</summary>
    public static string StartLine(LieutenantBuffsTestingRule rule, LieutenantSkillsTestingRule skills, LieutenantTestingRule lieutenants) =>
        $"Lieutenant buffs: {rule} (" + (rule == LieutenantBuffsTestingRule.Off
            ? "Iron Wall, Lethargy, Vision, Assist, Stealth and Confuse change nothing on the server"
            : $"Iron Wall event 57, Lethargy event 58 ({LethargyTicks} ticks a cast), Vision and Stealth event 59, Confuse event 60, Empower " +
              $"and Weaken event 61, Assist x{AssistRecovery} of urns, Protect and Elixirs; Stun is the client's own reaction, Rally has no effect; " +
              (rule == LieutenantBuffsTestingRule.Withdraw ? "a lasting skill holds until the player falls"
                  : $"a lasting skill holds {LieutenantSkills.CastDuration.TotalSeconds:0} s a cast") +
              (skills == LieutenantSkillsTestingRule.Off ? "; no effect: lieutenantSkills is off"
                  : lieutenants != LieutenantTestingRule.Fight ? "; no effect: the lieutenants do not fight" : "")) + ").";

    /// <summary>The start line of testing.lieutenantArmor.</summary>
    public static string ArmorStartLine(LieutenantArmorTestingRule rule, LieutenantTestingRule lieutenants) =>
        $"Lieutenant armor: {rule} (" + (rule == LieutenantArmorTestingRule.Off
            ? "a lieutenant has the client's own armor, 0"
            : $"a standing lieutenant gets event 57 armor {HyperArmor} from its master's first Lieutenant upgrade on" +
              (lieutenants == LieutenantTestingRule.Off ? "; no effect: lieutenants are off" : "")) + ").";
}
