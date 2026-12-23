using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

public static class ConfrontWireCodec
{
    public const ushort EntryRequest = 0x0801;
    public const ushort BattlefieldRequest = 0x1201;
    public const ushort MockMapsRequest = 0x1B01;
    public const byte BattlefieldRequestTail = 0xFF;

    /// <summary>0801 byte a: the room tier + 1; 4 is the Musou tier (3), which has no rank rule.</summary>
    public const byte MusouTierByte = ArenaWireCodec.MusouTier + 1;

    public static byte[] BuildEntry(int sequence, CampaignWorld world, PvpKind kind)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(kind);
        var cities = CampaignEntryWireCodec.EncodeCities(world);
        var forces = CampaignEntryWireCodec.EncodeForces(world);
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(EntryRequest);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        writer.WriteByte(MusouTierByte);
        writer.WriteByte(0);
        writer.WriteByte(0);
        writer.WriteUInt32(0);
        writer.WriteByte(0);
        writer.WriteByte(0);
        foreach (var time in PreviewTimes(kind))
            writer.WriteInt32(time);
        writer.WriteUInt16((ushort)cities.Length);
        writer.WriteBytes(cities);
        writer.WriteUInt16((ushort)forces.Length);
        writer.WriteBytes(forces);
        return writer.ToArray();
    }

    /// <summary>The 21 per-map times: the kind's time limit for each of its maps, in 60 units a second.</summary>
    public static int[] PreviewTimes(PvpKind kind)
    {
        ArgumentNullException.ThrowIfNull(kind);
        if (MeleeMaps.Wide) return MeleeMaps.PreviewTimes(kind);
        var times = new int[ArenaWireCodec.PreviewDwordCount];
        foreach (var map in kind.Maps)
            times[map] = kind.TimeLimitSeconds * ArenaWireCodec.PreviewUnitsPerSecond;
        return times;
    }

    private static Configuration.MeleeRowsTestingRule _rowRule = Configuration.MeleeRowsTestingRule.Placeholder;

    /// <summary>The rule of every Melee row built afterwards (set once at start).</summary>
    public static void UseRowRule(Configuration.MeleeRowsTestingRule rule) => _rowRule = rule;

    public static Configuration.MeleeRowsTestingRule RowRule => _rowRule;

    /// <summary>A row of the kind's maps: battlefield +5 and Force +6.</summary>
    public static ArenaWireCodec.BattlefieldRow Row(PvpKind kind, byte battlefield, byte force, ushort rooms, ushort players,
        byte own = 0, CampaignWorld? world = null)
    {
        ArgumentNullException.ThrowIfNull(kind);
        if (_rowRule != Configuration.MeleeRowsTestingRule.Cities || own == 0 || world is null ||
            !WorldBattlefieldEdges.TryGet(battlefield, out var first, out var second))
            if (MeleeMaps.Wide) return new ArenaWireCodec.BattlefieldRow(rooms, players, battlefield, force, 0, ArenaWireCodec.NoTroops, 0, MeleeMaps.For(kind)); else
            return new ArenaWireCodec.BattlefieldRow(rooms, players, battlefield, force, 0, ArenaWireCodec.NoTroops, 0, kind.Maps);
        var (ownCity, enemyCity) = EdgeCities(world, own, force, first, second);
        if (MeleeMaps.Wide) return new ArenaWireCodec.BattlefieldRow(rooms, players, battlefield, force, 0, 0, 0, MeleeMaps.For(kind)) { OwnCity = ownCity, EnemyCity = enemyCity };
        return new ArenaWireCodec.BattlefieldRow(rooms, players, battlefield, force, 0, 0, 0, kind.Maps)
        {
            OwnCity = ownCity,
            EnemyCity = enemyCity,
        };
    }

    /// <summary>
    /// Which arm's city is whose: a city one of the two Forces owns is that Force's; with neither owned, the lower Force id takes the first
    /// arm, so both viewers of a pair agree.
    /// </summary>
    public static (byte Own, byte Enemy) EdgeCities(CampaignWorld world, byte own, byte enemy, byte first, byte second)
    {
        ArgumentNullException.ThrowIfNull(world);
        byte OwnerOf(byte city) => city < world.Cities.Count ? world.Cities[city].Owner : (byte)0;
        if (OwnerOf(first) == own || OwnerOf(second) == enemy) return (first, second);
        if (OwnerOf(second) == own || OwnerOf(first) == enemy) return (second, first);
        return own < enemy ? (first, second) : (second, first);
    }

    public static ArenaWireCodec.BattlefieldRow Row(PvpKind kind, byte force, ushort rooms, ushort players) =>
        Row(kind, kind.Row, force, rooms, players);

    /// <summary>The enemies a Melee row offers.</summary>
    public static IReadOnlyList<(byte Battlefield, byte Enemy)> MeleeRows(CampaignWorld world, byte own)
    {
        ArgumentNullException.ThrowIfNull(world);
        return world.Forces.Select(force => force.Force).Where(force => force != 0 && force != own).Distinct()
            .Select(enemy => (PairBattlefield(own, enemy), enemy)).ToArray();
    }

    /// <summary>
    /// The battlefield of a pair of Forces, the same whichever side asks (0807 carries only the battlefield): Wei-Shu Chang Ban, Wei-Wu Ru
    /// Xu Kou, Shu-Wu Ling Ling.
    /// </summary>
    public static byte PairBattlefield(byte first, byte second)
    {
        // testing.scenarioPvpWorld: a Force of scenario 10 meets on the battlefield of its camp's kingdom (5 Wei, 7 Wu, 9 Shu).
        if (Scenario.ScenarioPvpWorld.Active) { first = Scenario.ScenarioPvpWorld.Kingdom(first); second = Scenario.ScenarioPvpWorld.Kingdom(second); }
        var (low, high) = first < second ? (first, second) : (second, first);
        return (low, high) switch
        {
            (CampaignWorld.Shu, CampaignWorld.Wei) => CampaignWorld.ChangBan,
            (CampaignWorld.Wu, CampaignWorld.Wei) => CampaignWorld.RuXuKou,
            (CampaignWorld.Wu, CampaignWorld.Shu) => CampaignWorld.LingLing,
            _ => CampaignWorld.ChangBan,
        };
    }

    public static byte[] BuildBattlefields(int sequence, IReadOnlyList<ArenaWireCodec.BattlefieldRow> rows) =>
        ArenaWireCodec.BuildBattlefields(sequence, rows, BattlefieldRequest);

    /// <summary>1B01: result 0 and the 20-byte map list, ended by 0xFF.</summary>
    public static byte[] BuildMockMaps(int sequence, PvpKind kind)
    {
        ArgumentNullException.ThrowIfNull(kind);
        if (MeleeMaps.Wide) return MeleeMaps.BuildMockMaps(sequence, kind);
        if (kind.Maps.Count is 0 or > ArenaWireCodec.MapListLength)
            throw new ArgumentOutOfRangeException(nameof(kind));
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(MockMapsRequest);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        for (var index = 0; index < ArenaWireCodec.MapListLength; index++)
            writer.WriteByte(index < kind.Maps.Count ? kind.Maps[index] : (byte)0xFF);
        return writer.ToArray();
    }
}
