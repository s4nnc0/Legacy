using System.Net;
using System.Text.Json;

namespace Legacy.Server.Configuration;

public sealed record EndpointOptions(string Address, int Port)
{
    public IPEndPoint ToEndPoint()
    {
        if (!IPAddress.TryParse(Address, out var address))
            throw new InvalidDataException($"Invalid endpoint address '{Address}'.");
        if (Port is < IPEndPoint.MinPort or > IPEndPoint.MaxPort)
            throw new InvalidDataException($"Invalid endpoint port {Port}.");
        return new IPEndPoint(address, Port);
    }
}

public sealed record StorageOptions(
    string Provider,
    string Path);

public sealed record LoginPresentationOptions(
    byte ScenarioId,
    byte WorldId,
    string AdvertisedGameAddress,
    string Notice);

public sealed record ServerOptions(
    EndpointOptions Launcher,
    EndpointOptions Login,
    EndpointOptions Game,
    EndpointOptions Battle,
    string ClientRoot,
    string SceneRoutesPath,
    StorageOptions Storage,
    LoginPresentationOptions LoginPresentation)
{
    public bool TraceTutorialActions { get; init; }
    public bool EnableTutorialFlowPreview { get; init; }
    // Testing switches (weapon loans in Battle Preparations); every one is off unless the configuration names it.
    public TestingOptions Testing { get; init; } = new();
    // Who owns the NPC groups of a PvP battle.
    public NpcAuthorityOptions NpcAuthority { get; init; } = new();

    public static ServerOptions Load(string[] args)
    {
        var configPath = ResolveConfigPath(args);
        var json = File.ReadAllText(configPath);
        var options = JsonSerializer.Deserialize<ServerOptions>(json, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        }) ?? throw new InvalidDataException("The server configuration is empty.");
        options = TestPeriodPreset.Apply(options, json);

        var configDirectory = Path.GetDirectoryName(configPath)
            ?? throw new InvalidDataException("Configuration path has no parent directory.");
        options = options with
        {
            ClientRoot = ResolvePath(configDirectory, options.ClientRoot),
            SceneRoutesPath = ResolvePath(configDirectory, options.SceneRoutesPath),
            Storage = options.Storage with
            {
                Path = ResolvePath(configDirectory, options.Storage.Path)
            }
        };
        options.Validate();
        return options;
    }

    private static string ResolvePath(string baseDirectory, string value)
        => Path.GetFullPath(Path.IsPathRooted(value) ? value : Path.Combine(baseDirectory, value));

    private static string ResolveConfigPath(string[] args)
    {
        for (var index = 0; index < args.Length; index++)
        {
            if (!string.Equals(args[index], "--config", StringComparison.OrdinalIgnoreCase))
                continue;
            if (++index >= args.Length)
                throw new ArgumentException("--config requires a path.");
            return Path.GetFullPath(args[index]);
        }

        var workingDirectoryConfig = Path.Combine(Environment.CurrentDirectory, "server.json");
        if (File.Exists(workingDirectoryConfig))
            return Path.GetFullPath(workingDirectoryConfig);

        var bundledConfig = Path.Combine(AppContext.BaseDirectory, "server.json");
        if (File.Exists(bundledConfig))
            return Path.GetFullPath(bundledConfig);

        throw new FileNotFoundException(
            "No server.json was found in the working directory or beside the executable.");
    }

    private void Validate()
    {
        var endpoints = new[]
        {
            Launcher.ToEndPoint(), Login.ToEndPoint(), Game.ToEndPoint(), Battle.ToEndPoint()
        };
        if (endpoints.Select(static endpoint => endpoint.Port).Distinct().Count() != endpoints.Length)
            throw new InvalidDataException("Server endpoint ports must be unique.");
        if (string.IsNullOrWhiteSpace(ClientRoot) || string.IsNullOrWhiteSpace(SceneRoutesPath))
            throw new InvalidDataException("Client and scene-route paths are required.");
        if (string.IsNullOrWhiteSpace(Storage.Provider) || string.IsNullOrWhiteSpace(Storage.Path))
        {
            throw new InvalidDataException("Storage provider configuration is required.");
        }
        if (Testing is null || !Enum.IsDefined(Testing.Weapons))
            throw new InvalidDataException("testing.weapons must be off, released, playable or playableWithCorruption.");
        if (Testing.Arsenal is null || Testing.Arsenal.Any(string.IsNullOrWhiteSpace) ||
            Testing.Arsenal.Contains("*") && Testing.Arsenal.Count > 1 ||
            Testing.Arsenal.Count > 0 && Testing.Weapons == WeaponTestingSet.Off)
            throw new InvalidDataException("testing.arsenal must be [], [\"*\"] or character names, and needs testing.weapons on.");
        if (!Enum.IsDefined(Testing.ArsenalRank))
            throw new InvalidDataException("testing.arsenalRank must be mixed or six.");
        if (!Enum.IsDefined(Testing.CharacterStatus))
            throw new InvalidDataException($"testing.characterStatus must be {CharacterStatusTestingRules.Allowed}; the configuration gives {Testing.CharacterStatus:D}.");
        if (!Enum.IsDefined(Testing.TownForceTable))
            throw new InvalidDataException($"testing.townForceTable must be {TownForceTableTestingRules.Allowed}; the configuration gives {Testing.TownForceTable:D}.");
        if (!Enum.IsDefined(Testing.NpcStats))
            throw new InvalidDataException("testing.npcStats must be off or retail.");
        if (!Enum.IsDefined(Testing.OwnerEvents))
            throw new InvalidDataException("testing.ownerEvents must be all or bound.");
        if (!Enum.IsDefined(Testing.SpecialGain))
            throw new InvalidDataException("testing.specialGain must be off or rise.");
        if (!Enum.IsDefined(Testing.WeaponBasic))
            throw new InvalidDataException("testing.weaponBasic must be off or battle.");
        if (!Enum.IsDefined(Testing.TemperFill))
            throw new InvalidDataException("testing.temperFill must be off or capacity.");
        if (!Enum.IsDefined(Testing.Damage))
            throw new InvalidDataException("testing.damage must be flat or formula.");
        if (!Enum.IsDefined(Testing.Forge))
            throw new InvalidDataException("testing.forge must be off, house or houseBlueBar.");
        if (!Enum.IsDefined(Testing.ForgeFurniture))
            throw new InvalidDataException("testing.forgeFurniture must be off or large.");
        if (!Enum.IsDefined(Testing.WeaponElement))
            throw new InvalidDataException("testing.weaponElement must be off or on.");
        if (!Enum.IsDefined(Testing.NpcHit))
            throw new InvalidDataException("testing.npcHit must be sixteenth or retail.");
        if (!Enum.IsDefined(Testing.NpcBars))
            throw new InvalidDataException("testing.npcBars must be raw or proportional.");
        if (!Enum.IsDefined(Testing.ElementDamage))
            throw new InvalidDataException("testing.elementDamage must be off or table.");
        if (!Enum.IsDefined(Testing.VorpalLevels))
            throw new InvalidDataException("testing.vorpalLevels must be orb or sum.");
        if (!Enum.IsDefined(Testing.HitAudit))
            throw new InvalidDataException("testing.hitAudit must be off or summary.");
        if (!Enum.IsDefined(Testing.Vorpal))
            throw new InvalidDataException("testing.vorpal must be off, half or full.");
        if (!Enum.IsDefined(Testing.WeaponEmblems))
            throw new InvalidDataException("testing.weaponEmblems must be off or on.");
        if (!Enum.IsDefined(Testing.OfficerBars))
            throw new InvalidDataException("testing.officerBars must be long or short.");
        if (!Enum.IsDefined(Testing.FillIns))
            throw new InvalidDataException("testing.fillIns must be off, standing or driven.");
        if (!Enum.IsDefined(Testing.NpcHitTrace))
            throw new InvalidDataException("testing.npcHitTrace must be off or on.");
        if (!Enum.IsDefined(Testing.AiSeed))
            throw new InvalidDataException("testing.aiSeed must be zero or seeded.");
        if (!Enum.IsDefined(Testing.FillInHit))
            throw new InvalidDataException("testing.fillInHit must be off or formula.");
        if (!Enum.IsDefined(Testing.ItemLoans))
            throw new InvalidDataException("testing.itemLoans must be off, all or base.");
        if (!Enum.IsDefined(Testing.TroopSurvivors))
            throw new InvalidDataException("testing.troopSurvivors must be retire or keep.");
        if (!Enum.IsDefined(Testing.SurvivorHold))
            throw new InvalidDataException("testing.survivorHold must be off or near.");
        if (!Enum.IsDefined(Testing.TroopMap))
            throw new InvalidDataException("testing.troopMap must be off or shared.");
        if (!Enum.IsDefined(Testing.NpcRetire))
            throw new InvalidDataException("testing.npcRetire must be home or seen.");
        if (!Enum.IsDefined(Testing.TroopShare))
            throw new InvalidDataException("testing.troopShare must be off or smart.");
        if (!Enum.IsDefined(Testing.NpcStreaming))
            throw new InvalidDataException("testing.npcStreaming must be radius, nearest or garrison.");
        if (!Enum.IsDefined(Testing.TroopSpawn))
            throw new InvalidDataException("testing.troopSpawn must be full or reserve.");
        if (!Enum.IsDefined(Testing.TroopRespawn))
            throw new InvalidDataException("testing.troopRespawn must be off, timer or blocks.");
        if (!Enum.IsDefined(Testing.TroopBaseReserve))
            throw new InvalidDataException("testing.troopBaseReserve must be off or pool.");
        if (!Enum.IsDefined(Testing.Lieutenants))
            throw new InvalidDataException("testing.lieutenants must be off, appear or fight.");
        if (!Enum.IsDefined(Testing.LieutenantChoice) ||
            Testing.LieutenantChoice != LieutenantChoiceTestingRule.Off && Testing.Lieutenants == LieutenantTestingRule.Off)
            throw new InvalidDataException("testing.lieutenantChoice must be off, catalog or house, and a list needs testing.lieutenants on.");
        if (!Enum.IsDefined(Testing.LieutenantPlace) || !Enum.IsDefined(Testing.LieutenantCommands))
            throw new InvalidDataException("testing.lieutenantPlace must be row or master, testing.lieutenantCommands off or call.");
        if (!Enum.IsDefined(Testing.Disconnects))
            throw new InvalidDataException("testing.disconnects must be forfeit or stand.");
        if (!Enum.IsDefined(Testing.FillInBattles))
            throw new InvalidDataException("testing.fillInBattles must be melee, alone or all.");
        if (!Enum.IsDefined(Testing.FillInDrivers))
            throw new InvalidDataException("testing.fillInDrivers must be team or emptyTeam.");
        if (!Enum.IsDefined(Testing.ScenarioPvpEntries))
            throw new InvalidDataException("testing.scenarioPvpEntries must be closed, mock, melee or all.");
        if (!Enum.IsDefined(Testing.BattleRewards) ||
            Testing.BattleRewards == BattleRewardsTestingRule.Retail && Testing.Progression != ProgressionTestingRule.Retail)
            throw new InvalidDataException("testing.battleRewards must be off or retail, and retail needs testing.progression retail.");
        if (Testing.BattleRewards == BattleRewardsTestingRule.Retail &&
            !(Testing.Progression == ProgressionTestingRule.Retail && LoginPresentation.ScenarioId == Legacy.Server.Game.Scenario.ScenarioTen.ScenarioId))
            throw new InvalidDataException("testing.battleRewards retail needs loginPresentation.scenarioId " +
                $"{Legacy.Server.Game.Scenario.ScenarioTen.ScenarioId}: only there the entries of the PvP battles that " +
                $"testing.scenarioPvpEntries does not open keep their native refusal; the configuration gives {LoginPresentation.ScenarioId}.");
        if (!Enum.IsDefined(Testing.MockResults))
            throw new InvalidDataException("testing.mockResults must be battle or retail.");
        if (!Enum.IsDefined(Testing.ResultsRank))
            throw new InvalidDataException($"testing.resultsRank must be off or retail; the configuration gives {Testing.ResultsRank:D}.");
        SupportEffectsTestingRules.Validate(Testing);
        if (!Enum.IsDefined(Testing.ScenarioPvpWorld))
            throw new InvalidDataException("testing.scenarioPvpWorld must be preview or scenario.");
        if (Testing.ScenarioPvpWorld == ScenarioPvpWorldTestingRule.Scenario &&
            !(Testing.Progression == ProgressionTestingRule.Retail && LoginPresentation.ScenarioId == Legacy.Server.Game.Scenario.ScenarioTen.ScenarioId))
            throw new InvalidDataException("testing.scenarioPvpWorld scenario needs testing.progression retail and loginPresentation.scenarioId " +
                $"{Legacy.Server.Game.Scenario.ScenarioTen.ScenarioId}: only there World Selection gives the Forces 5 / 7 / 9; the configuration " +
                $"gives progression {Testing.Progression} and scenario {LoginPresentation.ScenarioId}.");
        // The Melee rows of scenario 10 under the Campaign world pair a Force 5 with 13, one camp on the client.
        if (Testing.ScenarioPvpEntries is ScenarioPvpEntriesTestingRule.Melee or ScenarioPvpEntriesTestingRule.All &&
            Testing.ScenarioPvpWorld != ScenarioPvpWorldTestingRule.Scenario &&
            Testing.Progression == ProgressionTestingRule.Retail && LoginPresentation.ScenarioId == Legacy.Server.Game.Scenario.ScenarioTen.ScenarioId)
            throw new InvalidDataException($"testing.scenarioPvpEntries {Testing.ScenarioPvpEntries.ToString().ToLowerInvariant()} opens the Melee rows, " +
                "which under scenario 10 need testing.scenarioPvpWorld scenario: under preview a Force 5 is offered 13 / 2 / 3, and 5 against 13 " +
                "is one camp on the client.");
        // The Arena row of scenario 10 under arenaForces any takes the creator's 0803 wire 7 / 8 without a bound and sends them to every
        // viewer (0809, 080B).
        if (Testing.ScenarioPvpEntries == ScenarioPvpEntriesTestingRule.All && Testing.ArenaForces != ArenaForcesTestingRule.Opposing &&
            Testing.Progression == ProgressionTestingRule.Retail && LoginPresentation.ScenarioId == Legacy.Server.Game.Scenario.ScenarioTen.ScenarioId)
            throw new InvalidDataException("testing.scenarioPvpEntries all opens the Arena under scenario 10; it needs testing.arenaForces " +
                "opposing (under any the room's Forces of the creator's 0803 are not bounded and reach every client of the room).");
        if (!Enum.IsDefined(Testing.EmptiedTeam))
            throw new InvalidDataException("testing.emptiedTeam must be wait or forfeit.");
        if (!Enum.IsDefined(Testing.NpcViews))
            throw new InvalidDataException("testing.npcViews must be shared, watch, permuted, shifted, wide or auto.");
        if (!global::Legacy.Server.Battle.SeatWire.Built(Testing.NpcViews))
            throw new InvalidDataException(global::Legacy.Server.Battle.SeatWire.NotBuiltLine(Testing.NpcViews));
        if (!Enum.IsDefined(Testing.NpcSlots))
            throw new InvalidDataException("testing.npcSlots must be trust or clear.");
        if (!Enum.IsDefined(Testing.GarrisonLog))
            throw new InvalidDataException("testing.garrisonLog must be lines or summary.");
        if (!Enum.IsDefined(Testing.CaptureFall))
            throw new InvalidDataException("testing.captureFall must be vanish or fall.");
        if (!Enum.IsDefined(Testing.PushArming))
            throw new InvalidDataException("testing.pushArming must be off or report.");
        if (!Enum.IsDefined(Testing.BattleLog))
            throw new InvalidDataException("testing.battleLog must be legacy or split.");
        if (!Enum.IsDefined(Testing.LieutenantGate) || Testing.LieutenantGate == LieutenantGateTestingRule.Confront && Testing.LieutenantChoice != LieutenantChoiceTestingRule.House)
            throw new InvalidDataException("testing.lieutenantGate must be off or confront, and confront needs testing.lieutenantChoice house.");
        if (!Enum.IsDefined(Testing.LieutenantKills))
            throw new InvalidDataException("testing.lieutenantKills must be bare or drops.");
        if (!Enum.IsDefined(Testing.MockSides))
            throw new InvalidDataException("testing.mockSides must be fewest or chosen.");
        if (!Enum.IsDefined(Testing.RoomStart))
            throw new InvalidDataException("testing.roomStart must be bothTeams or anyTeam.");
        if (!Enum.IsDefined(Testing.RoomPreparation))
            throw new InvalidDataException("testing.roomPreparation must be legacy or timed.");
        if (!Enum.IsDefined(Testing.CompanionAssignments))
            throw new InvalidDataException("testing.companionAssignments must be transient or saved.");
        if (!Enum.IsDefined(Testing.WeaponShop))
            throw new InvalidDataException($"testing.weaponShop must be off or blacksmith; the configuration gives {Testing.WeaponShop:D}.");
        if (!Enum.IsDefined(Testing.TimeOutJudgment))
            throw new InvalidDataException("testing.timeOutJudgment must be knockouts, judgment or lobby.");
        if (!Enum.IsDefined(Testing.FillInCredit))
            throw new InvalidDataException("testing.fillInCredit must be commander or client.");
        if (!Enum.IsDefined(Testing.GearSlots))
            throw new InvalidDataException($"testing.gearSlots must be off or max; the configuration gives {Testing.GearSlots:D}.");
        if (!Enum.IsDefined(Testing.WeaponDurability))
            throw new InvalidDataException("testing.weaponDurability must be raw or full.");
        if (!Enum.IsDefined(Testing.EndSettle))
            throw new InvalidDataException("testing.endSettle must be off or withdrawals.");
        if (!Enum.IsDefined(Testing.WithdrawTiming))
            throw new InvalidDataException("testing.withdrawTiming must be revive or corpse.");
        if (!Enum.IsDefined(Testing.BaseElementCapture))
            throw new InvalidDataException("testing.baseElementCapture must be orb or fixed.");
        if (!Enum.IsDefined(Testing.LieutenantCredit) || !Enum.IsDefined(Testing.NpcCredit))
            throw new InvalidDataException("testing.lieutenantCredit must be none or master, testing.npcCredit none or team.");
        if (!Enum.IsDefined(Testing.ItemStacks))
            throw new InvalidDataException($"testing.itemStacks must be five, toolChest or clientMax; the configuration gives {Testing.ItemStacks:D}.");
        if (!Enum.IsDefined(Testing.ArmorySlots))
            throw new InvalidDataException("testing.armorySlots must be four or max.");
        if (!Enum.IsDefined(Testing.LoomFurniture))
            throw new InvalidDataException("testing.loomFurniture must be off, masters or mastersAll.");
        if (!Enum.IsDefined(Testing.Loom))
            throw new InvalidDataException("testing.loom must be off or element.");
        if (!Enum.IsDefined(Testing.GearElement))
            throw new InvalidDataException("testing.gearElement must be off or on.");
        if (!Enum.IsDefined(Testing.LoomDyes))
            throw new InvalidDataException("testing.loomDyes must be off or merchant.");
        if (!Enum.IsDefined(Testing.GearColours))
            throw new InvalidDataException("testing.gearColours must be off or town.");
        if (!Enum.IsDefined(Testing.LoomDyeList))
            throw new InvalidDataException($"testing.loomDyeList must be firstPage or dyeableFirst; the configuration gives {Testing.LoomDyeList:D}.");
        if (!Enum.IsDefined(Testing.LoomSew))
            throw new InvalidDataException($"testing.loomSew must be off or infiniteCloth; the configuration gives {Testing.LoomSew:D}.");
        if (!Enum.IsDefined(Testing.Fences))
            throw new InvalidDataException("testing.fences must be solid or break.");
        if (!Enum.IsDefined(Testing.CampaignSpectators))
            throw new InvalidDataException($"testing.campaignSpectators must be admit or refuse; the configuration gives {Testing.CampaignSpectators:D}.");
        if (!Enum.IsDefined(Testing.MeleeMaps))
            throw new InvalidDataException("testing.meleeMaps must be today, retail, all or allMaps.");
        if (!Enum.IsDefined(Testing.ArenaMaps))
            throw new InvalidDataException("testing.arenaMaps must be shuiXian, stronghold, bothStrongholds, retailMelee or allMaps.");
        if (!Enum.IsDefined(Testing.ArenaMaps))
            throw new InvalidDataException("testing.arenaMaps must be shuiXian, stronghold, bothStrongholds or retailMelee.");
        if (!Enum.IsDefined(Testing.ModifyValues))
            throw new InvalidDataException("testing.modifyValues must be off or retail.");
        if (!Enum.IsDefined(Testing.EmblemPoints))
            throw new InvalidDataException("testing.emblemPoints must be retail, free or unrestricted.");
        if (!Enum.IsDefined(Testing.Burn))
            throw new InvalidDataException("testing.burn must be off or ticks.");
        if (!Enum.IsDefined(Testing.SilentOwner))
            throw new InvalidDataException($"testing.silentOwner must be keep or handOver; the configuration gives {Testing.SilentOwner:D}.");
        if (!Enum.IsDefined(Testing.BurnPaths))
            throw new InvalidDataException($"testing.burnPaths must be off or hits; the configuration gives {Testing.BurnPaths:D}.");
        if (!Enum.IsDefined(Testing.Weather) || !Enum.IsDefined(Testing.WeatherDamage))
            throw new InvalidDataException("testing.weather must be off, bootstrap, event, eventTimed or randomCycle, testing.weatherDamage off or multiplier.");
        if (!Enum.IsDefined(Testing.TestWallet))
            throw new InvalidDataException("testing.testWallet must be off or full.");
        if (!Enum.IsDefined(Testing.Ores))
            throw new InvalidDataException($"testing.ores must be off or infinite; the configuration gives {Testing.Ores:D}.");
        if (!Enum.IsDefined(Testing.LoomScrolls))
            throw new InvalidDataException($"testing.loomScrolls must be off or infinite; the configuration gives {Testing.LoomScrolls:D}.");
        if (!Enum.IsDefined(Testing.SpecialChance))
            throw new InvalidDataException("testing.specialChance must be retail or always.");
        if (!Enum.IsDefined(Testing.Grinding))
            throw new InvalidDataException("testing.grinding must be off or blacksmith.");
        if (!Enum.IsDefined(Testing.ElementStates))
            throw new InvalidDataException("testing.elementStates must be off or freeze.");
        if (!Enum.IsDefined(Testing.Boundaries))
            throw new InvalidDataException("testing.boundaries must be solid or capture.");
        if (!Enum.IsDefined(Testing.ArenaMaps))
            throw new InvalidDataException("testing.arenaMaps must be shuiXian, stronghold or bothStrongholds.");
        if (!Enum.IsDefined(Testing.BlacksmithCost))
            throw new InvalidDataException("testing.blacksmithCost must be retail or free.");
        if (!Enum.IsDefined(Testing.PeerStops))
            throw new InvalidDataException("testing.peerStops must be walk or stop.");
        if (!Enum.IsDefined(Testing.PeerCompanions))
            throw new InvalidDataException("testing.peerCompanions must be off or shown.");
        if (!Enum.IsDefined(Testing.PeerMounts))
            throw new InvalidDataException("testing.peerMounts must be off or linked.");
        if (!Enum.IsDefined(Testing.BaseElements))
            throw new InvalidDataException("testing.baseElements must be white, pairs, pairsNeutralWhite or each.");
        if (NpcAuthority is null || !Enum.IsDefined(NpcAuthority.Broker) || NpcAuthority.SeatLogSeconds is < 5 or > 600)
            throw new InvalidDataException("npcAuthority.broker must be live, shadow or legacy and seatLogSeconds 5..600.");
        if (!Enum.IsDefined(Testing.CharacterInfo))
            throw new InvalidDataException($"testing.characterInfo must be empty or gold; the configuration gives {Testing.CharacterInfo:D}.");
        if (!Enum.IsDefined(Testing.CampaignPreparation))
            throw new InvalidDataException($"testing.campaignPreparation must be off, panel or carry; the configuration gives {Testing.CampaignPreparation:D}.");
        if (!Enum.IsDefined(Testing.FriendlyBombs))
            throw new InvalidDataException($"testing.friendlyBombs must be off or jumpCharge; the configuration gives {Testing.FriendlyBombs:D}.");
        if (!Enum.IsDefined(Testing.CampaignForces))
            throw new InvalidDataException($"testing.campaignForces must be world or camp; the configuration gives {Testing.CampaignForces:D}.");
        NpcAuthority.ValidateLag();
        // The guild's frames, their stall check and the battle marks run in the party's modules (Game.Guild).
        if (Testing.Guild == GuildTestingRule.Retail && Testing.Party != PartyTestingRule.Retail)
            throw new InvalidDataException("testing.guild retail needs testing.party retail.");
        if (Testing.GuildCreation == GuildCreationTestingRule.Simple && Testing.Guild != GuildTestingRule.Retail)
            throw new InvalidDataException("testing.guildCreation simple needs testing.guild retail.");
        if (Testing.GuildNames == GuildNamesTestingRule.Retail && Testing.Guild != GuildTestingRule.Retail)
            throw new InvalidDataException("testing.guildNames retail needs testing.guild retail.");
        // testing.progression retail: scenario 10 (Game.Scenario.ScenarioTen); under off it stays refused.
        if (Testing.Progression == ProgressionTestingRule.Retail && LoginPresentation.ScenarioId == Legacy.Server.Game.Scenario.ScenarioTen.ScenarioId)
        {
            if (!IPAddress.TryParse(LoginPresentation.AdvertisedGameAddress, out var scenarioTen) ||
                scenarioTen.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork ||
                LoginPresentation.WorldId is < 1 or > 8 ||
                string.IsNullOrWhiteSpace(LoginPresentation.Notice))
                throw new InvalidDataException("Login presentation configuration is invalid.");
        }
        else
        if (!IPAddress.TryParse(LoginPresentation.AdvertisedGameAddress, out var advertised) ||
            advertised.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork ||
            LoginPresentation.ScenarioId is < 1 or > 9 ||
            LoginPresentation.WorldId is < 1 or > 8 ||
            string.IsNullOrWhiteSpace(LoginPresentation.Notice))
        {
            throw new InvalidDataException("Login presentation configuration is invalid.");
        }
        Legacy.Server.Login.ServerListKeys.Check(Testing.ServerListKeys, LoginPresentation.ScenarioId);
    }
}
