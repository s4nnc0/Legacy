namespace Legacy.Server.Game;

/// <summary>Successor scripts of the town guide conversation (LoadData/0020 selectors 2701xx).</summary>
public static class TownGuideDialogue
{
    public const int Introduction = 270120;
    public const int Topics = 270121;
    public const int Services = 270122;
    public const int MarshalRole = 270123;
    public const int ClerkRole = 270124;
    public const int InstructorRole = 270125;
    public const int Battles = 270126;
    public const int Quests = 270127;
    public const int MessengerRole = 270129;
    public const int BattleBasics = 270131;
    public const int SergeantRole = 270133;
    public const int MeleeReceptionistRole = 270135;

    // Market guide of the Petty Official.
    public const int MarketOfficial = 270102;
    public const int MarketTopics = 270103;
    public const int TailorTopic = 270104;
    public const int MerchantTopic = 270105;
    public const int BlacksmithTopic = 270106;
    public const int AntiqueDealerTopic = 270107;
    public const int AdministratorTopic = 270128;
    public const int BeauticianTopic = 270198;
    public const int PeachNymphTopic = 270199;

    private static readonly Dictionary<int, Dictionary<int, int>> Successors = new()
    {
        [Introduction] = new() { [2] = Topics },
        [Topics] = new() { [13] = Services, [14] = Battles, [15] = Quests },
        [Services] = new()
        {
            [5] = Topics, [6] = ClerkRole, [7] = InstructorRole, [10] = MarshalRole,
            [12] = MessengerRole, [14] = SergeantRole, [15] = MeleeReceptionistRole,
        },
        [MarshalRole] = new() { [3] = Services, [4] = Topics },
        [ClerkRole] = new() { [3] = Services, [4] = Topics },
        [InstructorRole] = new() { [3] = Services, [4] = Topics },
        [MessengerRole] = new() { [3] = Services, [4] = Topics },
        [SergeantRole] = new() { [3] = Services, [4] = Topics },
        [MeleeReceptionistRole] = new() { [3] = Services, [4] = Topics },
        [Battles] = new() { [5] = BattleBasics, [6] = Topics },
        [Quests] = new() { [2] = Topics },
        [BattleBasics] = new() { [3] = Battles, [4] = Topics },
        // Petty Official: the introduction hands over to the topic menu.
        [MarketOfficial] = new() { [0] = MarketTopics },
        // 270103 menu: 6 Tailor, 7 Merchant, 8 Blacksmith, 9 Antique Dealer, 10 Broker, 11 Administrator, 12 About the Beautician, 13 About
        // the Peach Nymph; 5 "I'm finished." closes.
        [MarketTopics] = new()
        {
            [6] = TailorTopic, [7] = MerchantTopic, [8] = BlacksmithTopic, [9] = AntiqueDealerTopic, [10] = MarketTopics,
            [11] = AdministratorTopic, [12] = BeauticianTopic, [13] = PeachNymphTopic,
        },
        [TailorTopic] = new() { [2] = MarketTopics },
        [MerchantTopic] = new() { [2] = MarketTopics },
        [BlacksmithTopic] = new() { [2] = MarketTopics },
        [AntiqueDealerTopic] = new() { [2] = MarketTopics },
        [AdministratorTopic] = new() { [2] = MarketTopics },
        [BeauticianTopic] = new() { [2] = MarketTopics },
        [PeachNymphTopic] = new() { [2] = MarketTopics },
    };

    public static bool TryGetSuccessor(int selector, int result, out int successor)
    {
        successor = 0;
        return Successors.TryGetValue(selector, out var returns) && returns.TryGetValue(result, out successor);
    }
}
