using System.Net;
using Legacy.Server.Domain;
using Legacy.Server.Game;
using Legacy.Server.Persistence;

namespace Legacy.Server.Battle.Split;

/// <summary>The match messages and the battle's own records, both ways.</summary>
public static class LinkMatchMap
{
    public static LinkCharacter ToLink(Character character)
    {
        ArgumentNullException.ThrowIfNull(character);
        return new LinkCharacter(character.Id, character.AccountId, character.Name, character.Origin, character.Gender,
            character.BodyType, character.Face, character.Hairstyle, character.Personality, character.SkinColor,
            character.HairColor, character.EyeColor, character.HeadEquipmentId, character.TorsoEquipmentId,
            character.ArmsEquipmentId, character.LegsEquipmentId, character.CapeEquipmentId, character.WeaponId,
            character.ServerId, character.SavedAt, character.CreatedAt, character.FirstBattleCompleted,
            character.EquippedWeaponInstanceId, character.Force);
    }

    /// <summary>The character as the battle reads it: no weapon copies, no owned weapon list, no House furniture.</summary>
    public static Character ToCharacter(LinkCharacter link)
    {
        ArgumentNullException.ThrowIfNull(link);
        return new Character(link.Id, link.AccountId, link.Name, link.Origin, link.Gender, link.BodyType, link.Face,
            link.Hairstyle, link.Personality, link.SkinColor, link.HairColor, link.EyeColor, link.HeadEquipmentId,
            link.TorsoEquipmentId, link.ArmsEquipmentId, link.LegsEquipmentId, link.CapeEquipmentId, link.WeaponId,
            link.ServerId, link.SavedAt, link.CreatedAt, link.FirstBattleCompleted)
        {
            EquippedWeaponInstanceId = link.EquippedWeaponInstanceId,
            Force = link.Force,
        };
    }

    public static LinkLoadout ToLink(ParticipantLoadout loadout)
    {
        ArgumentNullException.ThrowIfNull(loadout);
        if (loadout.Emblem1 != 0 || loadout.Emblem6 != 0 || loadout.WeaponElement is not null) return ToLink(loadout with { Emblem1 = 0, Emblem6 = 0, WeaponElement = null }) with
            { Emblem1 = LinkBattleCopy.ToLink(loadout.Emblem1), Emblem6 = LinkBattleCopy.ToLink(loadout.Emblem6), WeaponElement = LinkBattleCopy.ToLink(loadout.WeaponElement) };
        if (loadout.GearColours is not null) return ToLink(loadout with { GearColours = null }) with { GearColours = BattleGearColours.ToLink(loadout.GearColours) };
        var temper = new byte[WeaponTemperRecord.Length];
        loadout.Temper.WriteTo(temper);
        var resist = new byte[GearResist.WireLength];
        (loadout.Resist ?? GearResist.None).WriteWire(resist);
        var gear = loadout.Gear;
        return new LinkLoadout(ToLink(loadout.Character), loadout.Weapon.CatalogId, loadout.Life, loadout.WeaponInstanceId,
            loadout.IsLoan, loadout.SpecialItemId, loadout.SupportItemId, temper,
            new LinkGearLine(gear.Attack, gear.Damage, gear.Defense, gear.Life, gear.Musou, gear.Speed, gear.Jump), resist,
            loadout.Lieutenant is { } lieutenant ? ToLink(lieutenant) : null);
    }

    public static ParticipantLoadout ToLoadout(LinkLoadout link, ClientWeaponCatalog weapons)
    {
        ArgumentNullException.ThrowIfNull(link);
        ArgumentNullException.ThrowIfNull(weapons);
        if (link.Emblem1 is not null || link.Emblem6 is not null || link.WeaponElement is not null) return ToLoadout(link with { Emblem1 = null, Emblem6 = null, WeaponElement = null }, weapons) with
            { Emblem1 = LinkBattleCopy.Emblem1Of(link.Emblem1), Emblem6 = LinkBattleCopy.Emblem6Of(link.Emblem6), WeaponElement = LinkBattleCopy.ElementOf(link.WeaponElement) };
        if (link.GearColours is not null) return ToLoadout(link with { GearColours = null }, weapons) with { GearColours = BattleGearColours.Of(link.GearColours) };
        if (!weapons.TryGet(link.WeaponCatalogId, out var weapon))
            throw new InvalidDataException($"Weapon {link.WeaponCatalogId} is not in the weapon catalog.");
        if (link.Temper is not { Length: WeaponTemperRecord.Length } temper)
            throw new InvalidDataException($"The temper record holds {WeaponTemperRecord.Length} bytes.");
        if (link.Resist is not { Length: GearResist.WireLength } resist)
            throw new InvalidDataException($"The resistance holds {GearResist.WireLength} bytes.");
        var gear = link.Gear ?? throw new InvalidDataException("A loadout carries its gear line.");
        return new ParticipantLoadout(ToCharacter(link.Character), weapon, link.Life)
        {
            WeaponInstanceId = link.WeaponInstanceId,
            IsLoan = link.IsLoan,
            SpecialItemId = link.SpecialItemId,
            SupportItemId = link.SupportItemId,
            Temper = new WeaponTemperRecord(temper[0], temper[1], temper[2], temper[3], temper[4], temper[5], temper[6], temper[7],
                temper[8], temper[9], temper[10]),
            Gear = new GearStatLine(gear.Attack, gear.Damage, gear.Defense, gear.Life, gear.Musou, gear.Speed, gear.Jump),
            Resist = GearResist.FromWire(resist),
            Lieutenant = link.Lieutenant is { } lieutenant ? ToLieutenant(lieutenant) : null,
        };
    }

    public static LinkLieutenant ToLink(LieutenantEntry lieutenant)
    {
        ArgumentNullException.ThrowIfNull(lieutenant);
        return new LinkLieutenant(lieutenant.Index, lieutenant.Name, lieutenant.Type, lieutenant.Weapon, lieutenant.Level,
            lieutenant.MaxLife, lieutenant.MaxMusou, lieutenant.FirstSkill, lieutenant.SecondSkill, lieutenant.ThirdSkill);
    }

    public static LieutenantEntry ToLieutenant(LinkLieutenant link)
    {
        ArgumentNullException.ThrowIfNull(link);
        return new LieutenantEntry(link.Index, link.Name, link.Type, link.Weapon)
        {
            Level = link.Level,
            MaxLife = link.MaxLife,
            MaxMusou = link.MaxMusou,
            FirstSkill = link.FirstSkill,
            SecondSkill = link.SecondSkill,
            ThirdSkill = link.ThirdSkill,
        };
    }

    public static LinkObject ToLink(CampaignMeleeObject item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return new LinkObject(item.ObjectId, item.Prototype, item.X, item.Z, item.Heading, item.Team, item.Placeholder, item.Leader);
    }

    public static CampaignMeleeObject ToObject(LinkObject link)
    {
        ArgumentNullException.ThrowIfNull(link);
        return new CampaignMeleeObject(link.ObjectId, link.Prototype, link.X, link.Z, link.Heading, link.Team)
        {
            Placeholder = link.Placeholder,
            Leader = link.Leader,
        };
    }

    public static LinkSpawn? ToLink(World.SceneSpawn? spawn) =>
        spawn is null ? null : new LinkSpawn(spawn.X, spawn.Z, spawn.Height, spawn.Heading);

    public static World.SceneSpawn? ToSpawn(LinkSpawn? link) =>
        link is null ? null : new World.SceneSpawn(link.X, link.Z, link.Height, link.Heading);

    public static LinkBase ToLink(CampaignMeleeBase item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return new LinkBase(item.Index, item.CellX, item.CellZ, item.Rotation, item.Walls, item.Side, item.Kind, item.Affinity,
            item.Extra, item.AssignedType);
    }

    public static CampaignMeleeBase ToBase(LinkBase link)
    {
        ArgumentNullException.ThrowIfNull(link);
        return new CampaignMeleeBase(link.Index, link.CellX, link.CellZ, link.Rotation, link.Walls, link.Side, link.Kind,
            link.Affinity, link.Extra) { AssignedType = link.AssignedType };
    }

    /// <summary>A participant with its loadout; <see cref="ArgumentException"/> without one (such a match stays in town).</summary>
    public static LinkParticipant ToLink(ArenaParticipant participant)
    {
        ArgumentNullException.ThrowIfNull(participant);
        var loadout = participant.Loadout ?? throw new ArgumentException(
            $"Participant {participant.Index} has no loadout; the match is not placed in the Battle process.", nameof(participant));
        return new LinkParticipant(participant.Index, participant.AccountId, participant.CharacterId, participant.Name,
            participant.Force, participant.WeaponId, ToLink(participant.Spawn), participant.SourceScene,
            ToLink(participant.SourceSpawn), participant.GameConnectionId, ToLink(loadout));
    }

    public static ArenaParticipant ToParticipant(LinkParticipant link, ClientWeaponCatalog weapons)
    {
        ArgumentNullException.ThrowIfNull(link);
        return new ArenaParticipant(link.Index, link.AccountId, link.CharacterId, link.Name, link.Force, link.WeaponId,
            ToObject(link.Spawn), link.SourceScene, ToSpawn(link.SourceSpawn), link.GameConnectionId)
        {
            Loadout = ToLoadout(link.Loadout, weapons),
        };
    }

    public static LinkRules ToLink(ArenaRules rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        if (rules.RoomForces is { } roomForces) return ToLink(rules with { RoomForces = null }) with { RoomForces = LinkRoomForces.ToLink(roomForces) };
        if (rules.Objective is not null || rules.Judgment is not null) return ToLink(rules with { Objective = null, Judgment = null }) with { Objective = rules.Objective, Judgment = rules.Judgment };
        return new LinkRules(rules.Name, rules.Mode, rules.Map, rules.Variant, rules.TimeLimitSeconds, rules.Battlefield,
            rules.Bases.Select(ToLink).ToArray())
        { RetreatPowerup = rules.RetreatPowerup == 1 ? null : rules.RetreatPowerup };
    }

    /// <summary>
    /// The rules without their NPC groups, scene objects and layouts: the Battle process builds those from map, variant and bases as the
    /// launch does.
    /// </summary>
    public static ArenaRules ToRules(LinkRules link)
    {
        ArgumentNullException.ThrowIfNull(link);
        if (link.RoomForces is { } roomForces) return ToRules(link with { RoomForces = null }) with { RoomForces = LinkRoomForces.ToForces(roomForces) };
        if (link.Objective is not null || link.Judgment is not null) return ToRules(link with { Objective = null, Judgment = null }) with { Objective = link.Objective, Judgment = link.Judgment };
        return new ArenaRules(link.Name, link.Mode, link.Map, link.Variant, link.TimeLimitSeconds, link.Bases.Select(ToBase).ToArray())
        {
            Battlefield = link.Battlefield,
            RetreatPowerup = link.RetreatPowerup ?? 1,
        };
    }

    public static LinkAdmission ToLink(BattleAdmission admission)
    {
        ArgumentNullException.ThrowIfNull(admission);
        return new LinkAdmission(admission.AccountId, admission.CharacterId, admission.RoomId, admission.SourceConnectionId,
            admission.Generation);
    }

    public static BattleAdmission ToAdmission(LinkAdmission link)
    {
        ArgumentNullException.ThrowIfNull(link);
        return new BattleAdmission(link.AccountId, link.CharacterId, link.RoomId, link.SourceConnectionId, link.Generation);
    }

    public static LinkLease ToLink(BattleAdmission admission, ReadOnlySpan<byte> token, IPAddress address, long expiresAtTick)
    {
        ArgumentNullException.ThrowIfNull(address);
        return new LinkLease(ToLink(admission), token.ToArray(), address.ToString(), expiresAtTick);
    }

    /// <summary>The address of a lease or an arm (<see cref="FormatException"/> when it is not one).</summary>
    public static IPAddress AddressOf(string address) => IPAddress.Parse(address);

    public static LinkSeatResult ToLink(ArenaBattleResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return new LinkSeatResult(result.AccountId, result.CharacterId, result.Team, (byte)result.Code, result.Knockouts,
            result.Withdrawals, result.Honor, result.Elapsed.Ticks, result.ReturnScene, ToLink(result.ReturnSpawn), result.Mode,
            result.Battlefield);
    }

    /// <summary>One seat's Results again, with the rows the message carries once.</summary>
    public static ArenaBattleResult ToSeatResult(Guid matchId, LinkSeatResult link, IReadOnlyList<ArenaResultRow> rows)
    {
        ArgumentNullException.ThrowIfNull(link);
        ArgumentNullException.ThrowIfNull(rows);
        return new ArenaBattleResult(matchId, link.AccountId, link.CharacterId, link.Team, (ArenaOutcomeCode)link.Code,
            link.Knockouts, link.Withdrawals, link.Honor, TimeSpan.FromTicks(link.ElapsedTicks), link.ReturnScene,
            ToSpawn(link.ReturnSpawn), rows)
        {
            Mode = link.Mode,
            Battlefield = link.Battlefield,
        };
    }

    public static LinkResultRow ToLink(ArenaResultRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return new LinkResultRow(row.Team, row.AccountId, row.CharacterId, row.Name, row.Knockouts, row.Withdrawals, row.Honor,
            row.TotalKnockouts, row.Occupied, row.Upgrades, row.WeaponId, row.ItemId);
    }

    public static ArenaResultRow ToRow(LinkResultRow link)
    {
        ArgumentNullException.ThrowIfNull(link);
        return new ArenaResultRow(link.Team, link.AccountId, link.CharacterId, link.Name, link.Knockouts, link.Withdrawals, link.Honor)
        {
            TotalKnockouts = link.TotalKnockouts,
            Occupied = link.Occupied,
            Upgrades = link.Upgrades,
            WeaponId = link.WeaponId,
            ItemId = link.ItemId,
        };
    }

    /// <summary>An Arena result; <see cref="ArgumentException"/> for a Campaign one (that goes in its own message).</summary>
    public static LinkBattleResult ToLink(BattleResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.Kind != BattleResultKind.Arena || result.Campaign is not null)
            throw new ArgumentException("A match message carries an Arena result only.", nameof(result));
        return new LinkBattleResult(result.ResultId, (short)result.Kind, result.FinishedAt,
            result.Receipt is { } receipt ? ToLink(receipt) : null, result.Wear.Select(ToLink).ToArray());
    }

    public static BattleResult ToResult(LinkBattleResult link)
    {
        ArgumentNullException.ThrowIfNull(link);
        return new BattleResult(link.ResultId, (BattleResultKind)link.Kind, link.FinishedAt,
            link.Receipt is { } receipt ? ToReceipt(receipt) : null, (link.Wear ?? []).Select(ToWear).ToArray());
    }

    public static LinkReceipt ToLink(ArenaMatchReceipt receipt)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        return new LinkReceipt(receipt.MatchId, receipt.Mode, receipt.FinishedAt, receipt.ElapsedSeconds, receipt.Code,
            receipt.FirstTeamKnockouts, receipt.SecondTeamKnockouts, receipt.Participants.Select(ToLink).ToArray());
    }

    public static ArenaMatchReceipt ToReceipt(LinkReceipt link)
    {
        ArgumentNullException.ThrowIfNull(link);
        return new ArenaMatchReceipt(link.MatchId, link.Mode, link.FinishedAt, link.ElapsedSeconds, link.Code,
            link.FirstTeamKnockouts, link.SecondTeamKnockouts, (link.Participants ?? []).Select(ToReceiptParticipant).ToArray());
    }

    public static LinkReceiptParticipant ToLink(ArenaMatchParticipant participant)
    {
        ArgumentNullException.ThrowIfNull(participant);
        return new LinkReceiptParticipant(participant.AccountId, participant.CharacterId, participant.Team, participant.Victory,
            participant.Defeat, participant.Knockouts, participant.Withdrawals, participant.Honor, participant.TotalKnockouts,
            participant.Occupied, participant.Upgrades);
    }

    public static ArenaMatchParticipant ToReceiptParticipant(LinkReceiptParticipant link)
    {
        ArgumentNullException.ThrowIfNull(link);
        return new ArenaMatchParticipant(link.AccountId, link.CharacterId, link.Team, link.Victory, link.Defeat, link.Knockouts,
            link.Withdrawals, link.Honor)
        {
            TotalKnockouts = link.TotalKnockouts,
            Occupied = link.Occupied,
            Upgrades = link.Upgrades,
        };
    }

    public static LinkWear ToLink(WeaponWearEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return new LinkWear(entry.AccountId, entry.CharacterId, entry.WeaponInstanceId, entry.Level, entry.Players, entry.Support);
    }

    public static WeaponWearEntry ToWear(LinkWear link)
    {
        ArgumentNullException.ThrowIfNull(link);
        return new WeaponWearEntry(link.AccountId, link.CharacterId, link.WeaponInstanceId, link.Level, link.Players, link.Support);
    }

    /// <summary>
    /// For each record the link carries: its link type, the fields that cross (record field → link field) and the fields that do not, each
    /// with the reason.
    /// </summary>
    internal static IReadOnlyList<LinkCoverage> Coverage { get; } =
    [
        new(typeof(Character), typeof(LinkCharacter), Same(typeof(LinkCharacter)), new Dictionary<string, string>
        {
            ["OwnedWeaponIds"] = "stays in town: the battle reads the loadout's weapon only",
            ["Weapons"] = "stays in town: the worn copy is the loadout's WeaponInstanceId",
            ["HouseFurniture"] = "stays in town: no battle reads the House",
        }),
        new(typeof(ParticipantLoadout), typeof(LinkLoadout), new Dictionary<string, string>
        {
            ["Character"] = "Character", ["Weapon"] = "WeaponCatalogId", ["Life"] = "Life", ["WeaponInstanceId"] = "WeaponInstanceId",
            ["IsLoan"] = "IsLoan", ["SpecialItemId"] = "SpecialItemId", ["SupportItemId"] = "SupportItemId", ["Temper"] = "Temper",
            ["GearColours"] = "GearColours",
            ["Gear"] = "Gear", ["Resist"] = "Resist", ["Lieutenant"] = "Lieutenant",
            ["Emblem1"] = "Emblem1", ["Emblem6"] = "Emblem6", ["WeaponElement"] = "WeaponElement",
        }, new Dictionary<string, string>()),
        new(typeof(ArenaParticipant), typeof(LinkParticipant), Same(typeof(LinkParticipant)), new Dictionary<string, string>
        {
            ["Team"] = "derived: Index % 2",
        }),
        new(typeof(ArenaRules), typeof(LinkRules), Same(typeof(LinkRules)), new Dictionary<string, string>
        {
            ["Sources"] = "built again from map, variant and bases (CampaignNpcPlanner draws nothing at random)",
            ["SceneObjects"] = "built again from map and variant (BattleSceneObjects)",
            ["Layouts"] = "the Battle process loads its own layouts",
        }),
        new(typeof(CampaignMeleeBase), typeof(LinkBase), Same(typeof(LinkBase)), new Dictionary<string, string>
        {
            ["Owner"] = "derived: Side", ["Type"] = "derived: AssignedType, Side, Kind", ["IsSupply"] = "derived: Type",
            ["IsFake"] = "derived: Type", ["CentreX"] = "derived: CellX", ["CentreZ"] = "derived: CellZ",
        }),
        new(typeof(CampaignMeleeObject), typeof(LinkObject), Same(typeof(LinkObject)), new Dictionary<string, string>()),
        new(typeof(World.SceneSpawn), typeof(LinkSpawn), Same(typeof(LinkSpawn)), new Dictionary<string, string>()),
        new(typeof(LieutenantEntry), typeof(LinkLieutenant), Same(typeof(LinkLieutenant)), new Dictionary<string, string>()),
        new(typeof(GearStatLine), typeof(LinkGearLine), Same(typeof(LinkGearLine)), new Dictionary<string, string>
        {
            ["IsZero"] = "derived: every stat",
        }),
        new(typeof(BattleAdmission), typeof(LinkAdmission), Same(typeof(LinkAdmission)), new Dictionary<string, string>()),
        new(typeof(ArenaBattleResult), typeof(LinkSeatResult), new Dictionary<string, string>
        {
            ["AccountId"] = "AccountId", ["CharacterId"] = "CharacterId", ["Team"] = "Team", ["Code"] = "Code",
            ["Knockouts"] = "Knockouts", ["Withdrawals"] = "Withdrawals", ["Honor"] = "Honor", ["Elapsed"] = "ElapsedTicks",
            ["ReturnScene"] = "ReturnScene", ["ReturnSpawn"] = "ReturnSpawn", ["Mode"] = "Mode", ["Battlefield"] = "Battlefield",
        }, new Dictionary<string, string>
        {
            ["MatchId"] = "the message's MatchId", ["Rows"] = "the message's Rows, once for every seat",
            ["IsVictory"] = "derived: Code, Team", ["IsDraw"] = "derived: Code", ["IsDefeat"] = "derived: Code, Team",
        }),
        new(typeof(ArenaResultRow), typeof(LinkResultRow), Same(typeof(LinkResultRow)), new Dictionary<string, string>()),
        new(typeof(BattleResult), typeof(LinkBattleResult), Same(typeof(LinkBattleResult)), new Dictionary<string, string>
        {
            ["Campaign"] = "a Campaign result has its own message (SoloFinished)",
        }),
        new(typeof(ArenaMatchReceipt), typeof(LinkReceipt), Same(typeof(LinkReceipt)), new Dictionary<string, string>()),
        new(typeof(ArenaMatchParticipant), typeof(LinkReceiptParticipant), Same(typeof(LinkReceiptParticipant)),
            new Dictionary<string, string>()),
        new(typeof(WeaponWearEntry), typeof(LinkWear), Same(typeof(LinkWear)), new Dictionary<string, string>()),
    ];

    /// <summary>Every field of the link type, under the same name in the record.</summary>
    private static Dictionary<string, string> Same(Type link) =>
        LinkCoverage.FieldsOf(link).ToDictionary(name => name, name => name, StringComparer.Ordinal);
}

/// <summary>One record the link carries: which of its fields cross (to which link field) and which stay, with the reason.</summary>
internal sealed record LinkCoverage(Type Record, Type Link, IReadOnlyDictionary<string, string> Carried,
    IReadOnlyDictionary<string, string> Left)
{
    /// <summary>The public instance fields of a record (its properties, without the compiler's EqualityContract).</summary>
    public static IEnumerable<string> FieldsOf(Type type) =>
        type.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            .Where(property => property.GetIndexParameters().Length == 0 && property.Name != "EqualityContract")
            .Select(property => property.Name);
}
