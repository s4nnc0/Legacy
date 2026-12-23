using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game;

public static class BlacksmithModifyValues
{
    /// <summary>Basic Value's sub-list rows 0..6 (labels 18:603..609) and Increase Value's 0..4.</summary>
    public const int BasicOptions = 7;

    public const int IncreaseOptions = 5;

    /// <summary>Basic Value's Speed and Jump rows, whose gem entry is 0xFF: 1 of every gem.</summary>
    public const uint SpeedOption = 5;

    public const uint JumpOption = 6;

    public const int BasicGems = 5;

    public const int IncreaseGems = 10;

    public const int AllGems = 1;

    private static readonly string[] Stats = ["Attack", "Damage", "Defense", "Life", "Musou", "Speed", "Jump"];

    // Basic Value: the base deltas Attack, Damage, Defense, Life, Musou, Speed, Jump that option 0..6 adds.
    private static readonly sbyte[][] BasicSimple =
    [
        [4, 0, -4, 0, 0, 0, 0],
        [0, 6, -4, 0, 0, 0, 0],
        [-2, -4, 4, 0, 0, 0, 0],
        [0, 0, 0, 8, -8, 0, 0],
        [0, 0, 0, -8, 8, 0, 0],
        [-2, -2, -2, 0, 0, 2, -2],
        [0, 0, 0, 0, 0, -2, 2],
    ];

    private static readonly sbyte[][] BasicDetailed =
    [
        [4, 0, -2, 0, 0, 0, 0],
        [0, 6, -2, 0, 0, 0, 0],
        [-1, -2, 4, 0, 0, 0, 0],
        [0, 0, 0, 8, -4, 0, 0],
        [0, 0, 0, -4, 8, 0, 0],
        [-1, -1, -1, 0, 0, 2, -1],
        [0, 0, 0, 0, 0, -1, 2],
    ];

    // Increase Value: the stat of option 0..4 rises by these; each of the other four falls by 2 (Simple) or 1 (Detailed).
    private static readonly sbyte[] IncreaseRises = [5, 8, 5, 10, 10];

    private const sbyte IncreaseSimpleLoss = -2;

    private const sbyte IncreaseDetailedLoss = -1;

    private static ModifyValuesTestingRule _rule = ModifyValuesTestingRule.Off;

    public static ModifyValuesTestingRule Rule => _rule;

    public static bool On => _rule == ModifyValuesTestingRule.Retail;

    /// <summary>The rule of every Modify afterwards (set once at start).</summary>
    public static void Use(ModifyValuesTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.modifyValues must be off or retail; the configuration gives {rule:D}.");
        _rule = rule;
    }

    /// <summary>Whether this kind is answered here: Basic or Increase Value under retail.</summary>
    public static bool Answers(uint kind) =>
        On && kind is BlacksmithModifyWireCodec.KindBasic or BlacksmithModifyWireCodec.KindIncrease;

    /// <summary>
    /// The deltas an option adds: seven base deltas for Basic Value, five increase deltas for Increase Value; empty for an option outside
    /// the sub-list, another kind or another task.
    /// </summary>
    public static IReadOnlyList<sbyte> Deltas(ushort task, uint kind, uint option)
    {
        if (task is not (BlacksmithModifyWireCodec.SimpleTask or BlacksmithModifyWireCodec.DetailedTask))
            return [];
        var simple = task == BlacksmithModifyWireCodec.SimpleTask;
        if (kind == BlacksmithModifyWireCodec.KindBasic && option < BasicOptions)
            return (simple ? BasicSimple : BasicDetailed)[option];
        if (kind == BlacksmithModifyWireCodec.KindIncrease && option < IncreaseOptions)
            return [.. Enumerable.Range(0, IncreaseOptions).Select(stat => stat == option
                ? IncreaseRises[stat]
                : simple ? IncreaseSimpleLoss : IncreaseDetailedLoss)];
        return [];
    }

    /// <summary>The copy after a Basic or Increase Value modification, or null and the reason it is refused.</summary>
    public static WeaponInstance? Modified(WeaponInstance saved, ushort task, uint kind, uint option, out string reason)
    {
        ArgumentNullException.ThrowIfNull(saved);
        reason = "";
        var deltas = Deltas(task, kind, option);
        if (deltas.Count == 0)
        {
            reason = $"kind {kind} option {option} is not on the {KindName(kind)} sub-list";
            return null;
        }
        int[] now = kind == BlacksmithModifyWireCodec.KindBasic
            ?
            [
                saved.AttackBaseValueDelta, saved.DamageBaseValueDelta, saved.DefenseBaseValueDelta, saved.LifeBaseValueDelta,
                saved.MusouBaseValueDelta, saved.SpeedBaseValueDelta, saved.JumpAbilityBaseValueDelta,
            ]
            :
            [
                saved.AttackIncreaseValueDelta, saved.DamageIncreaseValueDelta, saved.DefenseIncreaseValueDelta,
                saved.LifeIncreaseValueDelta, saved.MusouIncreaseValueDelta,
            ];
        var after = new sbyte[now.Length];
        for (var stat = 0; stat < now.Length; stat++)
        {
            var value = now[stat] + deltas[stat];
            if (value is < sbyte.MinValue or > sbyte.MaxValue)
            {
                reason = $"{Stats[stat]} delta {now[stat]} + {deltas[stat]} leaves the signed byte";
                return null;
            }
            after[stat] = (sbyte)value;
        }
        return kind == BlacksmithModifyWireCodec.KindBasic
            ? saved with
            {
                AttackBaseValueDelta = after[0], DamageBaseValueDelta = after[1], DefenseBaseValueDelta = after[2],
                LifeBaseValueDelta = after[3], MusouBaseValueDelta = after[4], SpeedBaseValueDelta = after[5],
                JumpAbilityBaseValueDelta = after[6],
            }
            : saved with
            {
                AttackIncreaseValueDelta = after[0], DamageIncreaseValueDelta = after[1], DefenseIncreaseValueDelta = after[2],
                LifeIncreaseValueDelta = after[3], MusouIncreaseValueDelta = after[4],
            };
    }

    /// <summary>The gems an option takes: 5 or 10 of the stat's gem, or 1 of every gem for Speed and Jump.</summary>
    public static IReadOnlyList<ItemStack> GemsOf(uint kind, uint option)
    {
        if (kind == BlacksmithModifyWireCodec.KindBasic && option is SpeedOption or JumpOption)
            return [.. BlacksmithWireCodec.Gems.Select(gem => new ItemStack(gem, AllGems))];
        if (kind == BlacksmithModifyWireCodec.KindBasic && option < SpeedOption)
            return [new ItemStack(BlacksmithWireCodec.Gems[option], BasicGems)];
        if (kind == BlacksmithModifyWireCodec.KindIncrease && option < IncreaseOptions)
            return [new ItemStack(BlacksmithWireCodec.Gems[option], IncreaseGems)];
        throw new ArgumentOutOfRangeException(nameof(option));
    }

    /// <summary>The retail charge: 229 gold or 228 Legacy Points of the kind's points row, and the option's gems.</summary>
    public static WeaponServiceCharge RetailCharge(ushort task, byte rank, uint kind, uint option)
    {
        var points = BlacksmithModifyWireCodec.PointsOf(kind);
        var gems = GemsOf(kind, option);
        return task == BlacksmithModifyWireCodec.SimpleTask
            ? new WeaponServiceCharge(BlacksmithModifyWireCodec.SimplePrice(rank, points, 0, 0), 0, gems)
            : new WeaponServiceCharge(0, BlacksmithModifyWireCodec.DetailedPrice(rank, points), gems);
    }

    /// <summary>What an option does, as the log names it.</summary>
    public static string Effect(ushort task, uint kind, uint option)
    {
        var deltas = Deltas(task, kind, option);
        var raised = Enumerable.Range(0, deltas.Count).Where(stat => deltas[stat] > 0);
        var lowered = Enumerable.Range(0, deltas.Count).Where(stat => deltas[stat] < 0);
        return string.Join(", ", raised.Concat(lowered).Select(stat => $"{Stats[stat]} {deltas[stat]:+0;-0}"));
    }

    public static string ValueNote(ushort task, uint kind, uint option) =>
        kind != BlacksmithModifyWireCodec.KindBasic ? ""
        : option == JumpOption ? ""
        : option == 4 && task == BlacksmithModifyWireCodec.DetailedTask ? ""
        : "";

    /// <summary>A Basic or Increase Value action on the issued copy <paramref name="saved"/> (not locked; the list is spent).</summary>
    internal static GameProtocolResult Apply(GameSessionContext session, IGameRepository repository, ushort task,
        BlacksmithModifyWireCodec.ModifyAction action, WeaponInstance saved, ArmoryRosterEntry shown, DateTimeOffset characterCreatedAt,
        Func<string, GameProtocolResult> refuse, Func<int, string, GameProtocolResult> fail)
    {
        var changed = Modified(saved, task, action.Kind, action.Option, out var reason);
        if (changed is null)
            return refuse(reason);
        var points = BlacksmithModifyWireCodec.PointsOf(action.Kind);
        var earned = Math.Min(WeaponUsageRule.EarnedModificationPoints(saved), WeaponInstance.MaximumUsedModificationPoints);
        if (saved.UsedModificationPoints + points > earned)
            return fail(BlacksmithModifyWireCodec.NotEnoughModifications,
                $"copy #{saved.Id} uses {saved.UsedModificationPoints} of {earned} modification points, {points} more needed");
        var used = (byte)(saved.UsedModificationPoints + points);
        WeaponInstance updated;
        try
        {
            updated = (changed with { UsedModificationPoints = used, Usage = WeaponUsageRule.SavedUsageFor(saved, used) }).Validate();
        }
        catch (InvalidDataException exception)
        {
            return refuse($"copy #{saved.Id}: {exception.Message}");
        }
        var retail = RetailCharge(task, shown.Definition.Rank, action.Kind, action.Option);
        WeaponServiceResult outcome;
        try
        {
            outcome = ((IWeaponServiceRepository)repository).ApplyWeaponService(session.AccountId, session.CharacterId,
                characterCreatedAt, saved, updated, BlacksmithCost.Free ? BlacksmithCost.NoCharge : retail);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ConsoleLog.Warning($"Game[{session.ConnectionId}] Blacksmith modify save failed ({exception.GetType().Name}); nothing changed.");
            return refuse("save failed");
        }
        var price = task == BlacksmithModifyWireCodec.SimpleTask ? $"{retail.Gold} gold" : $"{retail.LegacyPoints} Legacy Points";
        var gems = retail.Items.Count == 1 ? $"{retail.Items[0].Quantity} of gem {retail.Items[0].ItemId}" : $"{AllGems} of each gem";
        switch (outcome.Outcome)
        {
            case WeaponServiceOutcome.Applied:
                ConsoleLog.Info($"Game[{session.ConnectionId}] Blacksmith modify: weapon #{saved.Id} catalog {saved.CatalogId} " +
                    $"{KindName(action.Kind)} {Stats[action.Option]}: {Effect(task, action.Kind, action.Option)}" +
                    $"{ValueNote(task, action.Kind, action.Option)} (base {Base(saved)} -> {Base(updated)}, increase {Increase(saved)} -> " +
                    $"{Increase(updated)}), modifications {saved.UsedModificationPoints} -> {used}, usage saved {saved.Usage} -> {updated.Usage}, " +
                    (BlacksmithCost.Free
                        ? $"blacksmithCost free: 0 taken (the retail price is {price} and {gems})."
                        : $"-{price} and -{gems} (now gold {outcome.Economy!.Gold}, Legacy Points {outcome.Economy.LegacyPoints})."));
                if (outcome.ArsenalCopyKept)
                    ConsoleLog.Info($"Game[{session.ConnectionId}] Arsenal Temper keep: weapon #{saved.Id} catalog {saved.CatalogId} " +
                        "is no longer the testing-arsenal copy; it is the character's own weapon from now on.");
                return GameProtocolResult.One(BlacksmithModifyWireCodec.BuildResult(task, action.Sequence,
                    new ArmoryRosterEntry(WeaponUsageRule.Project(WeaponUpgradeValues.ProjectRises(updated)), shown.Definition)));
            case WeaponServiceOutcome.InsufficientGold:
                return fail(BlacksmithModifyWireCodec.InsufficientGold, $"price {price}, gold {outcome.Economy?.Gold}");
            case WeaponServiceOutcome.InsufficientLegacyPoints:
                return fail(BlacksmithModifyWireCodec.InsufficientLegacyPoints, $"price {price}, Legacy Points {outcome.Economy?.LegacyPoints}");
            case WeaponServiceOutcome.NotEnoughItems:
                return fail(BlacksmithModifyWireCodec.NotEnoughGems, $"{gems} needed");
            default:
                return refuse(outcome.Outcome.ToString());
        }
    }

    private static string KindName(uint kind) => kind == BlacksmithModifyWireCodec.KindBasic ? "Basic Value" : "Increase Value";

    private static string Base(WeaponInstance copy) =>
        $"{copy.AttackBaseValueDelta}/{copy.DamageBaseValueDelta}/{copy.DefenseBaseValueDelta}/{copy.LifeBaseValueDelta}/" +
        $"{copy.MusouBaseValueDelta}/{copy.SpeedBaseValueDelta}/{copy.JumpAbilityBaseValueDelta}";

    private static string Increase(WeaponInstance copy) =>
        $"{copy.AttackIncreaseValueDelta}/{copy.DamageIncreaseValueDelta}/{copy.DefenseIncreaseValueDelta}/" +
        $"{copy.LifeIncreaseValueDelta}/{copy.MusouIncreaseValueDelta}";

    /// <summary>The start line of testing.modifyValues.</summary>
    public static string StartLine(ModifyValuesTestingRule rule, BlacksmithTestingRule blacksmith) =>
        "Blacksmith modify values: " + (rule == ModifyValuesTestingRule.Retail
            ? blacksmith.HasFlag(BlacksmithTestingRule.Modify)
                ? "retail (Modify ▸ Basic Value, 1 modification point, and Increase Value, 2 points, answer by the " +
                  "table, Simple and Detailed losses apart: Basic Value changes the base values the Weapon Info shows, Increase " +
                  "Value the upgrade values the Weapon Info's ( n ) and the battle's levels add; Basic takes 5 of the stat's gem " +
                  "(Speed and Jump 1 of every gem), Increase 10; the modify line's \"Basic and Increase Value are refused\" no " +
                  "longer holds)."
                : "retail (no effect: testing.blacksmith has no modify, so no Modify row answers)."
            : "off (Basic and Increase Value are refused).");
}
