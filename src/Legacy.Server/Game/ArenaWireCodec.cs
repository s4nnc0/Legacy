using System.Buffers.Binary;
using Legacy.Server.Configuration;
using Legacy.Server.Domain;
using Legacy.Server.Protocol;

namespace Legacy.Server.Game;

/// <summary>Replies of the Arena row of the Sergeant and of its room (application 9 in mode 0x10).</summary>
public static partial class ArenaWireCodec
{
    public const ushort EntryRequest = 0x1C01;
    public const ushort BattlefieldRequest = 0x1C02;
    public const ushort RoomIdsRequest = 0x0807;
    public const ushort RoomPageRequest = 0x0809;
    public const ushort TierProbeRequest = 0x080E;
    public const ushort CreateRequest = 0x0803;
    public const ushort JoinRequest = 0x0805;

    public const byte ArenaMode = 0x10;

    /// <summary>Map 17: table 2 index 18, "Shui Xian Village" (LoadData/4001); layout entries 136..143.</summary>
    public const byte ShuiXianVillage = 17;

    /// <summary>Victory condition 5 ("Confront", table 8 index 316).</summary>
    public const byte ConfrontVariant = 5;

    /// <summary>Row +5 = 0x29: past the 41 battlefields; the row draw names the Force of +6 instead.</summary>
    public const byte TerrainSelection = 0x29;

    public const int NoTroops = 0x7FFFFFFF;

    public const byte MusouTier = 3;

    public const int CityRecordCount = 30;
    public const int PreviewDwordCount = 21;
    public const int PreviewUnitsPerSecond = 60;
    public const int MaximumCityBlobLength = 0xF0;
    public const int BattlefieldRowLength = 47;
    public const int MaximumBattlefieldRows = 41; // 4 + 41 * 52 = 0x858
    public const int MapListLength = 20;
    public const int MaximumCachedRoomIds = 160;
    public const int MaximumRoomPage = 19;
    public const int MaximumDescriptorLength = 0xD40;
    public const int RequestConfigurationLength = CampaignRoomWireCodec.RequestConfigurationLength;
    public const int ConfigurationLength = CampaignRoomWireCodec.ConfigurationLength;
    public const int DescriptorLength = CampaignRoomWireCodec.DescriptorLength;
    public const int TeamCapacity = 4;
    public const int TeamCount = 2;

    /// <summary>03:00 of room waiting time, the Campaign room's value.</summary>
    public const int WaitingTimer = CampaignRoomWireCodec.WaitingTimer;

    /// <summary>The time preview of map 17 in the selector.</summary>
    public const int ArenaSeconds = 6 * 60;

    public const int RequestEnvelopeLength = 13; // Opcode, sequence, task, mode, target

    // Configuration wire offsets.
    internal const int ModeOffset = 6;
    internal const int OwnForceOffset = 7;
    internal const int EnemyForceOffset = 8;
    internal const int TimerOffset = 26;
    internal const int TaskOffset = 50;
    internal const int MapOffset = 56;
    internal const int CapacityOffset = 58;
    internal const int TierOffset = 60;
    internal const int BattlefieldOffset = 62;
    internal const int VictoryConditionOffset = 112;
    internal const int TimeLimitOffset = 42;
    internal const int EquippedItemsOffset = 113;
    internal const int HandicapOffset = 114;
    internal const int RetreatPowerupOffset = 115;
    internal const int JudgmentOffset = 116;

    /// <summary>Retreat Powerup "Remain": the flask icon of the room's regulation is lit.</summary>
    public const byte RetreatPowerupRemain = 1;
    public const byte RetreatPowerupEnhanced = 3;

    private static volatile ArenaTimeTestingRule _arenaTimeRule = ArenaTimeTestingRule.Retail;

    /// <summary>How long an Arena battle lasts (testing.arenaTime, set once at start in both roles).</summary>
    public static ArenaTimeTestingRule ArenaTimeRule => _arenaTimeRule;

    /// <summary>The time limit of an Arena room under testing.arenaTime tenMinutes (the timer shows 10:00).</summary>
    public const int ArenaTenMinutesSeconds = 10 * 60;

    /// <summary>The time an Arena room offers and its match lasts.</summary>
    public static int ArenaRoomSeconds => _arenaTimeRule == ArenaTimeTestingRule.TenMinutes ? ArenaTenMinutesSeconds : ArenaSeconds;

    /// <summary>Sets the rule; a value outside the enum is refused and the rule stays.</summary>
    public static void UseArenaTimeRule(ArenaTimeTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.arenaTime must be retail or tenMinutes; the configuration gives {rule:D}.");
        _arenaTimeRule = rule;
    }

    /// <summary>The start line of testing.arenaTime.</summary>
    public static string ArenaTimeStartLine(ArenaTimeTestingRule rule) =>
        $"Arena time: {rule} (" + (rule == ArenaTimeTestingRule.TenMinutes
            ? "the preview of every map the Arena offers (map 17; under testing.arenaMaps its other terrains too), the room's time " +
              $"limit and the match's rules carry {ArenaTenMinutesSeconds} s; Melee and Mock keep their own times"
            : $"{ArenaSeconds} s at map 17") + ").";

    private static volatile RetreatPowerupTestingRule _retreatPowerupRule = RetreatPowerupTestingRule.Remain;

    /// <summary>The Retreat Powerup a Mock or Melee room carries at wire 115 (testing.retreatPowerup, set once at start).</summary>
    public static RetreatPowerupTestingRule RetreatPowerupRule => _retreatPowerupRule;

    /// <summary>Sets the rule; a value outside the enum is refused and the rule stays.</summary>
    public static void UseRetreatPowerupRule(RetreatPowerupTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException(
                $"testing.retreatPowerup must be remain, room or enhanced; the configuration gives {rule:D}.");
        _retreatPowerupRule = rule;
    }

    /// <summary>The start line of testing.retreatPowerup.</summary>
    public static string RetreatPowerupStartLine(RetreatPowerupTestingRule rule) => $"Retreat Powerup: {rule} (" + (rule switch
    {
        RetreatPowerupTestingRule.Room => "a Mock or Melee room carries its creator's 0..2 at wire 115, 3 only while the client " +
            "build check refuses the original client; Arena and Quick Melee rooms Remain",
        RetreatPowerupTestingRule.Enhanced => "a Mock or Melee room carries Remain at wire 115, its creator's 3 while the client " +
            "build check refuses the original client; Arena and Quick Melee rooms Remain",
        _ => "every Mock and Melee room carries Remain at wire 115",
    }) + ").";

    /// <summary>The Retreat Powerup of a room under testing.retreatPowerup room or enhanced, from the creator's 0803 request.</summary>
    internal static byte RoomRetreatPowerup(byte asked, byte mode) =>
        mode is not (0 or 1) ? RetreatPowerupRemain :
        asked == RetreatPowerupEnhanced ? (Login.ClientBuildCheck.Enforced ? RetreatPowerupEnhanced : RetreatPowerupRemain) :
        _retreatPowerupRule == RetreatPowerupTestingRule.Room && asked < RetreatPowerupEnhanced ? asked : RetreatPowerupRemain;

    /// <summary>Judgment "Commander K.O.s".</summary>
    public const byte JudgmentCommanderKnockouts = 2;
    private const int SharedPrefixLength = 167;
    private const int RequestTailOffset = 192;

    /// <summary>The fields of a 0803 configuration the Arena task fills in.</summary>
    public readonly record struct CreateSettings(byte Mode, byte OwnForce, byte EnemyForce, byte Map, byte Tier,
        byte Battlefield, byte VictoryCondition);

    public sealed record BattlefieldRow(ushort FirstCount, ushort SecondCount, byte Battlefield, byte Force,
        int Troops, int TroopsLimit, byte Background, IReadOnlyList<byte> Maps)
    {
        /// <summary>Row +8: the city of the viewer's side, the panel's left name.</summary>
        public byte OwnCity { get; init; }

        /// <summary>Row +7: the city of the row's Force, the panel's right name.</summary>
        public byte EnemyCity { get; init; }
    }

    /// <summary>A player of a room as the descriptor shows it.</summary>
    public sealed record RoomPlayer(int Team, int Slot, Character Character, bool Ready, bool Recipient, int Id)
    {
        /// <summary>The Battle Preparations choice of the seat (080C); null shows the saved equipment.</summary>
        public ArenaRoomRegistry.SeatPick? Pick { get; init; }
    }

    public static byte[] BuildEntry(int sequence, ReadOnlySpan<byte> cities, bool limitedInvite,
        IReadOnlyList<int> previewTimes)
    {
        ArgumentNullException.ThrowIfNull(previewTimes);
        if (cities.Length != CityRecordCount * 5 || cities.Length > MaximumCityBlobLength)
            throw new ArgumentOutOfRangeException(nameof(cities));
        if (previewTimes.Count != PreviewDwordCount || previewTimes.Any(time => time < 0))
            throw new ArgumentOutOfRangeException(nameof(previewTimes));
        var writer = Begin(EntryRequest, sequence, 0);
        writer.WriteByte(1);
        writer.WriteByte(0);
        writer.WriteByte(0);
        writer.WriteByte(limitedInvite ? (byte)1 : (byte)0);
        foreach (var time in previewTimes)
            writer.WriteInt32(time);
        writer.WriteUInt16((ushort)cities.Length);
        writer.WriteBytes(cities);
        return writer.ToArray();
    }

    /// <summary>The 21 preview times: the Arena map alone, in 60 units per second.</summary>
    public static int[] PreviewTimes()
    {
        var times = new int[PreviewDwordCount];
        if (_arenaTimeRule != ArenaTimeTestingRule.Retail) times[ShuiXianVillage] = ArenaRoomSeconds * PreviewUnitsPerSecond; else
        times[ShuiXianVillage] = ArenaSeconds * PreviewUnitsPerSecond;
        return times;
    }

    public static byte[] BuildBattlefields(int sequence, IReadOnlyList<BattlefieldRow> rows) =>
        BuildBattlefields(sequence, rows, BattlefieldRequest);

    /// <summary>The rows of 1C02 or of the Melee's 1201.</summary>
    public static byte[] BuildBattlefields(int sequence, IReadOnlyList<BattlefieldRow> rows, ushort opcode)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count is 0 or > MaximumBattlefieldRows)
            throw new ArgumentOutOfRangeException(nameof(rows));
        var blob = new NetworkPacketWriter();
        blob.WriteUInt16((ushort)rows.Count);
        blob.WriteByte(0);
        foreach (var row in rows)
            blob.WriteBytes(EncodeRow(row));
        var bytes = blob.ToArray();
        var writer = Begin(opcode, sequence, 0);
        writer.WriteUInt16((ushort)bytes.Length);
        writer.WriteBytes(bytes);
        return writer.ToArray();
    }

    public static byte[] EncodeRow(BattlefieldRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (row.Maps.Count is 0 or > MapListLength || row.Maps.Any(map => map == 0xFF))
            throw new ArgumentOutOfRangeException(nameof(row));
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(row.FirstCount);
        writer.WriteUInt16(row.SecondCount);
        writer.WriteByte(0);
        writer.WriteByte(row.Battlefield);
        writer.WriteByte(row.Force);
        writer.WriteByte(row.EnemyCity);
        writer.WriteByte(row.OwnCity);
        writer.WriteInt32(0);
        writer.WriteInt32(0);
        writer.WriteInt32(row.Troops);
        writer.WriteInt32(row.TroopsLimit);
        writer.WriteByte(row.Background);
        for (var index = 0; index < MapListLength; index++)
            writer.WriteByte(index < row.Maps.Count ? row.Maps[index] : (byte)0xFF);
        writer.WriteByte(0);
        var bytes = writer.ToArray();
        if (bytes.Length != BattlefieldRowLength)
            throw new InvalidOperationException("An Arena row has another length.");
        return bytes;
    }

    /// <summary>The one Arena row: the viewer's Force, terrain selection, map 17 only.</summary>
    public static BattlefieldRow ArenaRow(byte force, ushort rooms, ushort players) =>
        new(rooms, players, TerrainSelection, force, 0, NoTroops, 0, [ShuiXianVillage]);

    public static byte[] BuildRoomIds(int sequence, IReadOnlyList<int> roomIds)
    {
        ArgumentNullException.ThrowIfNull(roomIds);
        if (roomIds.Count > MaximumCachedRoomIds)
            throw new ArgumentOutOfRangeException(nameof(roomIds));
        var writer = Begin(RoomIdsRequest, sequence, 0);
        writer.WriteByte(MaximumRoomPage);
        writer.WriteUInt16((ushort)roomIds.Count);
        foreach (var id in roomIds)
            writer.WriteInt32(id);
        return writer.ToArray();
    }

    public static byte[] BuildRoomPage(int sequence, IReadOnlyList<byte[]> descriptors)
    {
        ArgumentNullException.ThrowIfNull(descriptors);
        if (descriptors.Count > MaximumRoomPage || descriptors.Any(blob => blob.Length is 0 or > MaximumDescriptorLength))
            throw new ArgumentOutOfRangeException(nameof(descriptors));
        var writer = Begin(RoomPageRequest, sequence, 0);
        writer.WriteByte((byte)descriptors.Count);
        foreach (var blob in descriptors)
        {
            writer.WriteUInt16((ushort)blob.Length);
            writer.WriteBytes(blob);
        }
        return writer.ToArray();
    }

    /// <summary>080E: result, then u32, u32 and u8.</summary>
    public static byte[] BuildTierProbe(int sequence, int result)
    {
        var writer = Begin(TierProbeRequest, sequence, result);
        writer.WriteInt32(0);
        writer.WriteInt32(0);
        writer.WriteByte(0);
        return writer.ToArray();
    }

    public static byte[] BuildCreate(int sequence, int roomId)
    {
        var writer = Begin(CreateRequest, sequence, 0);
        writer.WriteInt32(roomId);
        return writer.ToArray();
    }

    public static byte[] BuildJoin(int sequence) => Begin(JoinRequest, sequence, 1).ToArray();

    /// <summary>A refusal of 1C01/0807/0809/080E/0803/0805: sequence and 0xFFFF1079.</summary>
    public static byte[] BuildRefusal(ushort opcode, int sequence) =>
        Begin(opcode, sequence, CityNpcMenus.BattleUnavailable).ToArray();

    public static bool TryReadSettings(ReadOnlySpan<byte> configuration, out CreateSettings settings)
    {
        settings = default;
        if (configuration.Length != RequestConfigurationLength)
            return false;
        settings = new CreateSettings(configuration[ModeOffset], configuration[OwnForceOffset],
            configuration[EnemyForceOffset], configuration[MapOffset], configuration[TierOffset],
            configuration[BattlefieldOffset], configuration[VictoryConditionOffset]);
        return true;
    }

    /// <summary>
    /// The room configuration: the creator's own 0803 settings in the 183-byte layout, with the fields the server decides.
    /// </summary>
    public static byte[] BuildConfiguration(ReadOnlySpan<byte> request) =>
        BuildConfiguration(request, ArenaMode, ShuiXianVillage, ArenaSeconds);

    /// <summary>
    /// The room configuration of a PvP kind: the creator's settings with the kind's room mode, the chosen map and the Confront melee type
    /// (the only type these battles implement).
    /// </summary>
    public static byte[] BuildConfiguration(ReadOnlySpan<byte> request, byte mode, byte map) =>
        BuildConfiguration(request, mode, map, 0);

    /// <summary>The configuration of a PvP room with the Confront regulation of the retail rooms.</summary>
    public static byte[] BuildConfiguration(ReadOnlySpan<byte> request, byte mode, byte map, int timeLimitSeconds)
    {
        var configuration = BuildBaseConfiguration(request, mode, map);
        configuration[EquippedItemsOffset] = 0;
        configuration[HandicapOffset] = 0;
        if (_retreatPowerupRule != RetreatPowerupTestingRule.Remain) configuration[RetreatPowerupOffset] = RoomRetreatPowerup(request[RetreatPowerupOffset], mode); else
        configuration[RetreatPowerupOffset] = RetreatPowerupRemain;
        configuration[JudgmentOffset] = JudgmentCommanderKnockouts;
        // No Capture/Defeat on the three base-free special terrains in the expanded selection.
        if (!MeleeMaps.ConfrontOnly(mode, map))
            MeleeObjectives.ApplyRoomRules(request, configuration, mode);
        LobbyJudgment.ApplyRoom(request, configuration, mode);
        if (MeleeMaps.Wide) timeLimitSeconds = MeleeMaps.RoomSeconds(mode, map, timeLimitSeconds);
        if (_arenaTimeRule != ArenaTimeTestingRule.Retail && mode == ArenaMode && timeLimitSeconds > 0)
            timeLimitSeconds = ArenaRoomSeconds;
        if (timeLimitSeconds > 0)
            BinaryPrimitives.WriteInt32BigEndian(configuration.AsSpan(TimeLimitOffset), timeLimitSeconds * PreviewUnitsPerSecond);
        return configuration;
    }

    private static byte[] BuildBaseConfiguration(ReadOnlySpan<byte> request, byte mode, byte map)
    {
        if (request.Length != RequestConfigurationLength || map >= CampaignMeleeLayouts.MapCount)
            throw new ArgumentOutOfRangeException(nameof(request));
        var configuration = new byte[ConfigurationLength];
        request[..SharedPrefixLength].CopyTo(configuration);
        configuration[SharedPrefixLength] = request[SharedPrefixLength];
        request[RequestTailOffset..].CopyTo(configuration.AsSpan(SharedPrefixLength + 1));
        configuration[ModeOffset] = mode;
        BinaryPrimitives.WriteInt32BigEndian(configuration.AsSpan(TimerOffset), ArenaRoomRegistry.InitialPreparationTimer(request));
        BinaryPrimitives.WriteUInt16BigEndian(configuration.AsSpan(TaskOffset), 0);
        configuration[CapacityOffset] = TeamCapacity;
        configuration[CapacityOffset + 1] = TeamCapacity;
        configuration[MapOffset] = map;
        configuration[VictoryConditionOffset] = ConfrontVariant;
        ClearAllianceFields(configuration, mode);
        return configuration;
    }

    public static byte[] ForClient(ReadOnlySpan<byte> configuration)
    {
        var copy = configuration.ToArray();
        foreach (var offset in new[] { OwnForceOffset, EnemyForceOffset })
            if (copy.Length > offset && CityForceRecords.CampOf(copy[offset]) is > 0 and var camp)
                copy[offset] = camp;
        return copy;
    }

    /// <summary>
    /// A room configuration with World Selection Forces at wire 7 and 8, the form the room keeps (joins and lists compare them with the
    /// characters' Forces).
    /// </summary>
    public static byte[] WithForces(byte[] configuration, byte own, byte enemy)
    {
        configuration[OwnForceOffset] = own;
        configuration[EnemyForceOffset] = enemy;
        return configuration;
    }

    /// <summary>The room descriptor.</summary>
    public static byte[] BuildDescriptorBlob(int roomId, IReadOnlyList<RoomPlayer> players, ReadOnlySpan<byte> configuration)
    {
        ArgumentNullException.ThrowIfNull(players);
        if (configuration.Length != ConfigurationLength)
            throw new ArgumentOutOfRangeException(nameof(configuration));
        var blob = new byte[DescriptorLength];
        BinaryPrimitives.WriteInt32BigEndian(blob, roomId);
        foreach (var player in players)
        {
            if (player.Team is < 0 or >= TeamCount || player.Slot is < 0 or >= TeamCapacity)
                throw new ArgumentOutOfRangeException(nameof(players));
            blob[4 + player.Team * CampaignRoomWireCodec.TeamHeaderLength]++;
            var row = BuildPlayer(player);
            row.CopyTo(blob, CampaignRoomWireCodec.HeaderLength +
                (player.Slot * TeamCount + player.Team) * CampaignRoomWireCodec.PlayerRowLength);
        }
        configuration.CopyTo(blob.AsSpan(CampaignRoomWireCodec.ConfigurationOffset));
        return blob;
    }

    /// <summary>080B of the room: as the Campaign room's, with every player of the room.</summary>
    public static byte[] BuildDescriptor(int sequence, int roomId, IReadOnlyList<RoomPlayer> players,
        ReadOnlySpan<byte> configuration)
    {
        var blob = BuildDescriptorBlob(roomId, players, configuration);
        var writer = Begin((ushort)GameOpcode.QuestRoomDescriptor, sequence, 0);
        writer.WriteInt32(roomId);
        writer.WriteUInt16((ushort)blob.Length);
        writer.WriteBytes(blob);
        writer.WriteInt32(0);
        writer.WriteInt32(0);
        return writer.ToArray();
    }

    /// <summary>
    /// 080A: status, handle, timer, byte (nonzero shows 0x70031 and the ten-second countdown), byte, and the four ready values of the
    /// recipient's own team (rows +4).
    /// </summary>
    public static byte[] BuildReady(int sequence, int roomId, int status, int timer, bool countdown,
        IReadOnlyList<bool> teamReady)
    {
        ArgumentNullException.ThrowIfNull(teamReady);
        if (teamReady.Count != TeamCapacity)
            throw new ArgumentOutOfRangeException(nameof(teamReady));
        var writer = Begin((ushort)GameOpcode.QuestRoomReady, sequence, status);
        writer.WriteInt32(roomId);
        writer.WriteInt32(timer);
        writer.WriteByte(countdown ? (byte)1 : (byte)0);
        writer.WriteByte(0);
        foreach (var ready in teamReady)
            writer.WriteInt32(ready ? 1 : 0);
        return writer.ToArray();
    }

    /// <summary>Room change pushed to the other players.</summary>
    public const ushort RoomUpdatePush = 0x6D03;

    /// <summary>Ready values pushed to the other players.</summary>
    public const ushort ReadyPush = 0x6D04;

    /// <summary>6D03 kind: 1 when a player came, 2 when one left (the sink accepts both alike).</summary>
    public const byte RoomJoined = 1, RoomLeft = 2;

    /// <summary>Countdown timer of an all-ready room: the UI shows 00:10 (FirstBattleLobbyCodec.ReadyTimer).</summary>
    public const int CountdownTimer = FirstBattleLobbyCodec.ReadyTimer;

    /// <summary>6D03: u32 kind, u16 length (at most 0xD40), the room descriptor.</summary>
    public static byte[] BuildRoomUpdate(byte kind, ReadOnlySpan<byte> descriptor)
    {
        if (kind is not (RoomJoined or RoomLeft) || descriptor.Length is 0 or > MaximumDescriptorLength)
            throw new ArgumentOutOfRangeException(nameof(kind));
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(RoomUpdatePush);
        writer.WriteUInt32(kind);
        writer.WriteUInt16((ushort)descriptor.Length);
        writer.WriteBytes(descriptor);
        return writer.ToArray();
    }

    /// <summary>
    /// 6D04: u32 (not read by the sink), u32 room id, u32 timer, u8 countdown, u8 team, four u32 ready values written to that team's rows
    /// +4.
    /// </summary>
    public static byte[] BuildReadyPush(int roomId, int timer, bool countdown, int team, IReadOnlyList<bool> ready)
    {
        ArgumentNullException.ThrowIfNull(ready);
        if (team is not (0 or 1) || ready.Count != TeamCapacity)
            throw new ArgumentOutOfRangeException(nameof(team));
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(ReadyPush);
        writer.WriteInt32(0);
        writer.WriteInt32(roomId);
        writer.WriteInt32(timer);
        writer.WriteByte(countdown ? (byte)1 : (byte)0);
        writer.WriteByte((byte)team);
        foreach (var value in ready)
            writer.WriteInt32(value ? 1 : 0);
        return writer.ToArray();
    }

    private static byte[] BuildPlayer(RoomPlayer player)
    {
        var character = player.Character ?? throw new ArgumentNullException(nameof(player));
        var row = new byte[CampaignRoomWireCodec.PlayerRowLength];
        BinaryPrimitives.WriteInt32BigEndian(row, player.Recipient ? GameWireCodec.PlayerEntityId : player.Id);
        BinaryPrimitives.WriteInt32BigEndian(row.AsSpan(4), player.Ready ? 1 : 0);
        BinaryPrimitives.WriteInt16BigEndian(row.AsSpan(10), SafeLook.Origin(character.Origin));
        BinaryPrimitives.WriteUInt16BigEndian(row.AsSpan(55), character.WeaponId);
        WriteName(row.AsSpan(128, 31), Login.CharacterNames.Wire(character.Name));
        if (CharacterStatus.On) CharacterStatusRows.WriteRoomRow(row);
        GameWireCodec.BuildAppearancePayload(character).CopyTo(row, 167);
        WritePick(row, player);
        WriteTemper(row, player);
        return row;
    }

    private static void WriteName(Span<byte> destination, string value)
    {
        var written = 0;
        foreach (var rune in value.EnumerateRunes())
        {
            if (written + rune.Utf8SequenceLength >= destination.Length) break;
            written += rune.EncodeToUtf8(destination[written..]);
        }
    }

    private static NetworkPacketWriter Begin(ushort opcode, int sequence, int result)
    {
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(opcode);
        writer.WriteInt32(sequence);
        writer.WriteInt32(result);
        return writer;
    }
}
