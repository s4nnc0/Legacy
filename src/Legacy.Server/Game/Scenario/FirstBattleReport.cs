using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Battle;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;
using Legacy.Server.World;

namespace Legacy.Server.Game.Scenario;

public static partial class FirstBattleReport
{
    public const int SuccessorSelector = 5730185;

    /// <summary>Script 5730205: the Instructor on an exit after the greeting, before a won First Battle.</summary>
    public const int RepeatedInstructorSelector = 5730205;

    /// <summary>Scripts 5730206 (Grade S) and 5730207 (below S): the Instructor's report after the battle, command 45 at its end.</summary>
    public const int InstructorAfterS = 5730206, InstructorAfterBelowS = 5730207;

    public const int HouseReminderSelector = 5730221;

    /// <summary>The own House as the client names it: 0x01000000 | the own entity.</summary>
    public const int OwnHouseKey = 0x01000000 | (GameWireCodec.PlayerEntityId & 0xFFFFFF);

    /// <summary>C2S / S2C 14:0D and C2S / S2C 035F, C2S 7605: not in <see cref="GameOpcode"/>.</summary>
    public const ushort DataOpcode = 0x140D, ConfirmOpcode = 0x035F, RefusedScriptOpcode = 0x7605;

    /// <summary>The grade S (event 22 command 33's value 7).</summary>
    public const byte GradeS = 7;

    /// <summary>The reward key of the report's confirmation: one for the character.</summary>
    public const string ReportRewardKey = "573/first-battle/report";

    public const ushort WangMangCoin = 2;
    public const byte CoinCount = 1, CoinFlag = 7;

    /// <summary>Wire 10: the battle's mode; the client wants not 0 and not 0x11 / 0x15.</summary>
    public const byte ReportKind = 9;

    public const byte PlayersArgument = 1;

    /// <summary>Wire 2656 not 0 and wire 2657 the change: the Durability window opens.</summary>
    public const byte DurabilityShown = 1;
    public const sbyte DurabilityChange = -1;

    /// <summary>Wire 2664: no second weapon (an empty slot is 0xFF; 0 would match the same record twice).</summary>
    public const byte NoSecondWeapon = 0xFF;

    /// <summary>The Honor bar of Recruit (Status 0): from 0, the next rank at 20.</summary>
    public const uint RecruitNextHonor = 20;

    // ---- the blob's wire offsets
    public const int RowAt = 39, RowLength = 69, PlayersArgumentAt = 1767, CoinsAt = 2349, CoinFlagsAt = 2541, DurabilityShownAt = 2656,
        DurabilityChangeAt = 2657, DurabilityKindAt = 2658, DurabilityMessageAt = 2659, DurabilitySlotAt = 2661, ElementChangeAt = 2662,
        ElementChangeAgainAt = 2663, SecondSlotAt = 2664;

    /// <summary>The Results row's fields as 13:02 writes them (FirstBattleResultsCodec: name 31, id +39, origin +43, K.O.s +49).</summary>
    public const int RowNameLength = 31, RowIdAt = 39, RowOriginAt = 43, RowKnockoutsAt = 49;

    /// <summary>The 035B body: count, three bytes, the seven header bytes, the Armory records from byte 11.</summary>
    public const int HeaderAt = 4, ArmoryAt = 11, WardrobeParts = 5, WardrobeRows = 90, GemSlots = 5, ItemSlots = 110;

    /// <summary>The most Armory records of 035B: slots 0..71.</summary>
    public const int MaximumArmoryRecords = 72;

    /// <summary>S2C 14:0D: result 1, u16 123, 123 bytes.</summary>
    public const int DataLength = 123;

    /// <summary>C2S 035F: opcode, sequence, u8, u8, u32, u16 length, that many bytes; the length at most 0x820.</summary>
    public const int ConfirmHeaderLength = 14, ConfirmBodyMaximum = 0x820;

    private static readonly int[] Plazas =
    [
        0x00030102, 0x00030103, 0x00030104, 0x00030202, 0x00030203, 0x00030204, 0x00030302, 0x00030303, 0x00030304,
    ];

    [ThreadStatic] private static int t_depth;
    private static readonly ConditionalWeakTable<GameSessionContext, SessionState> States = new();

    /// <summary>Whether a call of <see cref="Around"/> is running on this thread (the processor's inner call).</summary>
    public static bool Inside => t_depth > 0;

    /// <summary>Whether the character of <paramref name="session"/> has ended the First Battle.</summary>
    public static bool PastFirstBattle(IGameRepository repository, GameSessionContext session) =>
        session.AccountId > 0 && session.CharacterId > 0 && ProgressOf(repository, session) is { } progress &&
        progress.Stage >= ScenarioStage.Report573;

    public static GameProtocolResult Around(GameProtocolProcessor processor, GameSessionContext session, ReadOnlySpan<byte> packet,
        WorldSnapshot world, IGameRepository repository, ClientWeaponCatalog weapons)
    {
        ArgumentNullException.ThrowIfNull(processor);
        ArgumentNullException.ThrowIfNull(session);
        t_depth++;
        // testing.progression retail: the House report's gear reads the processor's gear catalog (RetailWardrobe).
        RetailWardrobe.UseForReport(processor.ReportGearCatalog);
        try
        {
            var request = Inbound(packet, world);
            if (TryReport(session, request, world, repository, weapons, out var answered))
                return Outbound(session, request, answered, world, repository);
            var response = processor.Process(session, request);
            // The House's Exit while enrolled in the Musou Dojo leads to the Courtyard, after every 0A10 retargeter of the processor.
            response = DojoHouseExit.Apply(session, request, response, world, repository);
            // The move to the Courtyard after the reward panel and the ruler's scene there, ahead of the scene-change check.
            response = CourtyardRuler.Apply(session, request, response, world, repository);
            // Zuo Ci's gates: a plaza reached from the Courtyard while 574, 545 or 546 is open (PlazaGates).
            response = PlazaGates.Apply(session, request, response, world, repository);
            if (SceneChanges(request, response)) FirstBattleReward.Withdraw(session, "a scene change");
            response = Arrival(session, request, response, world, repository);
            return Outbound(session, request, response, world, repository);
        }
        finally
        {
            t_depth--;
        }
    }

    // ---- the House key on the wire

    /// <summary>C2S 030A and 0C1A naming <see cref="OwnHouseKey"/> name the server's House; every other packet as it is.</summary>
    public static byte[] Inbound(ReadOnlySpan<byte> packet, WorldSnapshot world)
    {
        if (packet.Length == 10 && BinaryPrimitives.ReadUInt16BigEndian(packet) is (ushort)GameOpcode.GameSync or (ushort)GameOpcode.SceneData &&
            BinaryPrimitives.ReadInt32BigEndian(packet[6..]) == OwnHouseKey && HouseKey(world) is { } house && house != OwnHouseKey)
        {
            var copy = packet.ToArray();
            BinaryPrimitives.WriteInt32BigEndian(copy.AsSpan(6), house);
            return copy;
        }
        return packet.ToArray();
    }

    public static int? HouseKey(WorldSnapshot world)
    {
        ArgumentNullException.ThrowIfNull(world);
        foreach (var scene in world.Scenes)
            if (scene.Kind == SceneKind.House && scene.Id == "house")
                return scene.Key;
        return null;
    }

    /// <summary>The wire offset of the scene key in an S2C packet that carries the House's key, or −1 (the scene key alone).</summary>
    public static int SceneKeyOffset(ReadOnlySpan<byte> packet)
    {
        if (packet.Length < 6)
            return -1;
        return (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(packet) switch
        {
            GameOpcode.SceneTransition => 2,
            GameOpcode.GameSync or GameOpcode.SceneData or GameOpcode.HouseFurnitureBootstrap
                when packet.Length >= 14 && BinaryPrimitives.ReadInt32BigEndian(packet[6..]) >= 0 => 10,
            _ => -1,
        };
    }

    // ---- the own 03:0F's field 16

    /// <summary>The wire offset of field 16 in an own 03:0F (entity 0x100, a result not below 0).</summary>
    public static int Field16Offset(ReadOnlySpan<byte> packet)
    {
        if (packet.Length < 2 || BinaryPrimitives.ReadUInt16BigEndian(packet) != (ushort)GameOpcode.EntityInfo)
            return -1;
        var status = CharacterStatus.OffsetOf(packet);
        if (status < 0)
            return -1;
        var guild = status + 10;
        if (guild >= packet.Length)
            return -1;
        var end = packet[guild..Math.Min(packet.Length, guild + 49)].IndexOf((byte)0);
        if (end < 0)
            return -1;
        var field16 = guild + end + 1;
        return field16 + 2 < packet.Length ? field16 : -1;
    }

    /// <summary>
    /// A copy of an own 03:0F with field 16 = <paramref name="value"/> and fields 17, 18 = 0; the same object when it holds them.
    /// </summary>
    public static byte[] WithField16(byte[] packet, byte value)
    {
        var at = Field16Offset(packet);
        if (at < 0 || (packet[at] == value && packet[at + 1] == 0 && packet[at + 2] == 0))
            return packet;
        var copy = packet.ToArray();
        copy[at] = value;
        copy[at + 1] = 0;
        copy[at + 2] = 0;
        return copy;
    }

    /// <summary>Whether the character's First Battle report waits for the House.</summary>
    public static bool ReportPending(CharacterProgress? progress) =>
        progress is { Stage: ScenarioStage.Report573, FirstBattleReportSettled: false };

    public static GameProtocolResult Outbound(GameSessionContext session, ReadOnlySpan<byte> request, GameProtocolResult response,
        WorldSnapshot world, IGameRepository repository)
    {
        ArgumentNullException.ThrowIfNull(response);
        var house = HouseKey(world);
        CharacterProgress? progress = null;
        var read = false;
        bool Pending()
        {
            if (!read)
            {
                progress = ProgressOf(repository, session);
                read = true;
            }
            // testing.progression retail: a quest battle's record that waits sets field 16 as well (SpoilsReport).
            return ReportPending(progress) || SpoilsReport.QuestPending(progress);
        }

        GameOutboundFrame[]? frames = null;
        for (var f = 0; f < response.Frames.Count; f++)
        {
            var frame = response.Frames[f];
            List<byte[]>? packets = null;
            for (var p = 0; p < frame.Packets.Count; p++)
            {
                var packet = frame.Packets[p];
                // The own 03:0F's field 16 is written with its other values (RetailProgressPackets.Apply, one read of the record).
                var written = packet;
                byte[]? ahead = null;
                var keyAt = SceneKeyOffset(packet);
                if (house is { } houseKey && keyAt >= 0 && BinaryPrimitives.ReadInt32BigEndian(packet.AsSpan(keyAt)) == houseKey)
                {
                    if (BinaryPrimitives.ReadUInt16BigEndian(packet) == (ushort)GameOpcode.SceneTransition && Pending())
                        ahead = OwnIdentity(session, repository, 1);
                    if (houseKey != OwnHouseKey)
                    {
                        written = ReferenceEquals(written, packet) ? packet.ToArray() : written;
                        BinaryPrimitives.WriteInt32BigEndian(written.AsSpan(keyAt), OwnHouseKey);
                    }
                }
                if (ReferenceEquals(written, packet) && ahead is null)
                {
                    packets?.Add(packet);
                    continue;
                }
                packets ??= [.. frame.Packets.Take(p)];
                if (ahead is not null)
                {
                    packets.Add(ahead);
                    ConsoleLog.Info($"Game[{session.ConnectionId}] First Battle report (retail): the own 03:0F with field 16 = 1 ahead of " +
                        $"680B to the House 0x{OwnHouseKey:X8}; the House's start creates task 160.");
                }
                packets.Add(written);
            }
            if (packets is null)
                continue;
            frames ??= [.. response.Frames];
            frames[f] = frame with { Packets = packets };
        }
        return frames is null ? response : response with { Frames = frames };
    }

    public static byte[]? OwnIdentity(GameSessionContext session, IGameRepository repository, byte field16)
    {
        var character = repository.GetCharacter(session.AccountId, session.CharacterId);
        if (character is null)
            return null;
        var packet = GameWireCodec.BuildEntityInfo(0, GameWireCodec.PlayerEntityId, character, session.Lieutenants);
        var shown = RetailProgressPackets.Apply(session, GameProtocolResult.One(packet), repository).Frames[0].Packets[0];
        var written = WithField16(shown, field16);
        // WithField16 keeps the object when the bytes hold the value already; the unasked body is always a packet of its own.
        return ReferenceEquals(written, packet) ? packet.ToArray() : written;
    }

    // ---- the report (class C, task 160)

    private static bool TryReport(GameSessionContext session, byte[] packet, WorldSnapshot world, IGameRepository repository,
        ClientWeaponCatalog weapons, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (packet.Length < 2 || session.AccountId <= 0 || session.CharacterId <= 0)
            return false;
        var opcode = BinaryPrimitives.ReadUInt16BigEndian(packet);
        switch (opcode)
        {
            case SettlementCodec.BattleReport when packet.Length == SettlementCodec.RequestLength:
                // The First Battle's report first; then the oldest quest record that waits (SpoilsReport).
                return TryOpen(session, packet, world, repository, out result) || SpoilsReport.TryOpen(session, packet, world, repository, weapons, out result);
            case SettlementCodec.Inventory when packet.Length == SettlementCodec.InventoryRequestLength &&
                                                BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(6)) == SettlementCodec.InventoryParam:
                return TryInventory(session, packet, repository, weapons, out result) || SpoilsReport.TryInventory(session, packet, repository, weapons, out result);
            case DataOpcode when packet.Length == SettlementCodec.RequestLength:
                result = GameProtocolResult.One(BuildData(Read32(packet, 2)));
                ConsoleLog.Info($"Game[{session.ConnectionId}] First Battle report (retail): 14:0D (seq {Read32(packet, 2)}) answered " +
                    $"result 1 with {DataLength} bytes 0.");
                return true;
            case ConfirmOpcode when packet.Length >= 6:
                // An open quest report takes its own 035F (SpoilsReport); every other 035F.
                if (SpoilsReport.TryConfirm(session, packet, repository, weapons, out result)) return true; else
                result = Confirm(session, packet, repository);
                return true;
            case RefusedScriptOpcode when packet.Length == 10:
                // A script of the quest engine ends or is aborted without 1114: its hand-in's offer withdrawn (QuestBoard).
                QuestBoard.Aborted(session, Read32(packet, 6));
                Refused(session, Read32(packet, 2), Read32(packet, 6));
                return true;
            case SettlementCodec.RewardPanel when packet.Length == SettlementCodec.RequestLength:
                PanelOpened(session);
                SpoilsReport.PanelOpened(session);
                return false;
            default:
                return false;
        }
    }

    /// <summary>S2C 14:0D: the echoed sequence, result 1, u16 123, 123 bytes 0.</summary>
    public static byte[] BuildData(int sequence)
    {
        var packet = new byte[12 + DataLength];
        BinaryPrimitives.WriteUInt16BigEndian(packet, DataOpcode);
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(2), sequence);
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(6), 1);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(10), DataLength);
        return packet;
    }

    /// <summary>S2C 035F: the echoed sequence and result 0.</summary>
    public static byte[] BuildConfirmed(int sequence)
    {
        var packet = new byte[10];
        BinaryPrimitives.WriteUInt16BigEndian(packet, ConfirmOpcode);
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(2), sequence);
        return packet;
    }

    private static bool TryOpen(GameSessionContext session, byte[] packet, WorldSnapshot world, IGameRepository repository,
        out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        var progress = ProgressOf(repository, session);
        if (!ReportPending(progress) || session.PendingSceneKey != 0 || !world.TryGetScene(session.CurrentSceneKey, out var scene) ||
            scene.Kind != SceneKind.House || repository.GetCharacter(session.AccountId, session.CharacterId) is not { } character)
            return false;
        var economy = (repository as ICharacterEconomyRepository)?.GetEconomy(session.AccountId, session.CharacterId);
        var sequence = Read32(packet, 2);
        // testing.progression retail: the one builder of every House report's blob (SpoilsReport.Blob573 = BuildReportBlob byte for byte).
        var blob = Configuration.ProgressionRules.Retail ? SpoilsReport.Blob573(character, progress!, economy) : BuildReportBlob(character, progress!, economy);
        var state = States.GetValue(session, _ => new SessionState());
        lock (state.Gate)
            state.Report = new Open(sequence, InventorySent: false);
        ConsoleLog.Info($"Game[{session.ConnectionId}] First Battle report (retail): 035A (seq {sequence}) with the blob of {blob.Length} " +
            $"bytes: grade {progress!.FirstBattleEvaluation}, {progress.FirstBattleKnockouts} K.O.s, Honor {FirstBattleHonor.BattleHonor} " +
            $"(now {progress.Honor}), Wang Mang Coin x{CoinCount}, Durability {DurabilityChange}.");
        result = GameProtocolResult.One(BuildReport(sequence, blob));
        return true;
    }

    /// <summary>S2C 035A: the echoed sequence, result 0, u16 length, the blob (no byte after it).</summary>
    public static byte[] BuildReport(int sequence, byte[] blob)
    {
        ArgumentNullException.ThrowIfNull(blob);
        if (blob.Length > SettlementCodec.BlobMaximum)
            throw new ArgumentException($"The report's blob is at most {SettlementCodec.BlobMaximum} bytes.", nameof(blob));
        var packet = new byte[12 + blob.Length];
        BinaryPrimitives.WriteUInt16BigEndian(packet, SettlementCodec.BattleReport);
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(2), sequence);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(10), (ushort)blob.Length);
        blob.CopyTo(packet, 12);
        return packet;
    }

    /// <summary>The blob of the First Battle's report (3035 bytes, no domestic block).</summary>
    public static byte[] BuildReportBlob(Character character, CharacterProgress progress, CharacterEconomy? economy)
    {
        ArgumentNullException.ThrowIfNull(character);
        ArgumentNullException.ThrowIfNull(progress);
        var (start, next) = HonorBand(progress.Status, progress.Honor);
        var blob = SettlementCodec.Blob(new SettlementBlob
        {
            Kind = ReportKind,
            Honor = FirstBattleHonor.BattleHonor,
            CurrentHonor = progress.Honor,
            RankStartHonor = start,
            NextRankHonor = next,
            ArmoryCapacity = (byte)(ArmorySlots.Active ? ArmorySlots.Capacity : ClientWeaponCatalog.ArmoryStorageCapacity),
            ItemKinds = RetailHouse.ItemTypes,
            StackLimit = ItemStacks.WireMaximum,
            CurrentOre = (byte)Math.Clamp(economy?.QuantityOf(ForgeRules.Ore) ?? 0, 0, byte.MaxValue),
        });
        WriteRow(blob.AsSpan(RowAt, RowLength), character, progress.FirstBattleKnockouts);
        blob[PlayersArgumentAt] = PlayersArgument;
        BinaryPrimitives.WriteUInt16BigEndian(blob.AsSpan(CoinsAt), WangMangCoin);
        blob[CoinFlagsAt] = CoinFlag;
        blob[DurabilityShownAt] = DurabilityShown;
        blob[DurabilityChangeAt] = unchecked((byte)DurabilityChange);
        blob[DurabilityKindAt] = 0;
        BinaryPrimitives.WriteUInt16BigEndian(blob.AsSpan(DurabilityMessageAt), 0);
        blob[DurabilitySlotAt] = 0;
        blob[ElementChangeAt] = 0;
        blob[ElementChangeAgainAt] = 0;
        blob[SecondSlotAt] = NoSecondWeapon;
        return blob;
    }

    /// <summary>The Results row as 13:02 writes it (FirstBattleResultsCodec.BuildData and FirstBattleHonor.WriteResultsRow).</summary>
    private static void WriteRow(Span<byte> row, Character character, ushort knockouts)
    {
        var written = 0;
        foreach (var rune in Login.CharacterNames.Wire(character.Name).EnumerateRunes())
        {
            if (written + rune.Utf8SequenceLength >= RowNameLength)
                break;
            written += rune.EncodeToUtf8(row[written..]);
        }
        BinaryPrimitives.WriteInt32BigEndian(row[RowIdAt..], character.Id);
        BinaryPrimitives.WriteInt16BigEndian(row[RowOriginAt..], SafeLook.Origin(character.Origin));
        BinaryPrimitives.WriteUInt16BigEndian(row[RowKnockoutsAt..], knockouts);
        row[FirstBattleHonor.ResultsHonorOffset] = FirstBattleHonor.BattleHonor;
        row[FirstBattleHonor.ResultsPlaceOffset] = FirstBattleHonor.FirstPlace;
    }

    /// <summary>
    /// The Honor bar's start and next rank: Recruit 0 and <see cref="RecruitNextHonor"/>; for any other Status 0 and the total + 1 at least
    /// 20.
    /// </summary>
    public static (uint Start, uint Next) HonorBand(byte status, uint honor) =>
        // testing.progression retail: the band of the Status from RankTable (Status 0: 0 / 20 as below).
        Configuration.ProgressionRules.Retail ? RankTable.Band(status, honor) :
        status == 0 ? (0u, RecruitNextHonor) : (0u, Math.Max(honor == uint.MaxValue ? honor : honor + 1, RecruitNextHonor));

    private static bool TryInventory(GameSessionContext session, byte[] packet, IGameRepository repository, ClientWeaponCatalog weapons,
        out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (!States.TryGetValue(session, out var state))
            return false;
        lock (state.Gate)
        {
            if (state.Report is not { InventorySent: false } open)
                return false;
            state.Report = open with { InventorySent = true };
        }
        var character = repository.GetCharacter(session.AccountId, session.CharacterId);
        var progress = ProgressOf(repository, session);
        var shown = ProgressSnapshot.Read(repository, session.AccountId, session.CharacterId);
        var officer = OfficerBonus.OfficerFor(shown, repository, session.AccountId, session.CharacterId);
        var records = character is null ? [] : ArmoryRecords(character, weapons);
        var sequence = Read32(packet, 2);
        // testing.progression retail: the snapshot of the held gems, item kinds and Old Coins (SpoilsInventory, the one builder of 035B).
        if (Configuration.ProgressionRules.Retail) result = GameProtocolResult.One(SpoilsInventory.Of(sequence, OfficerBonus.BattleHeader(officer), records,
            (repository as ICharacterEconomyRepository)?.GetEconomy(session.AccountId, session.CharacterId), progress?.OldCoins,
            character is null ? null : (character, RetailWardrobe.GroupsOf(character, progress, RetailWardrobe.Gear)))); else
        result = GameProtocolResult.One(BuildInventory(sequence, OfficerBonus.BattleHeader(officer), records, progress?.OldCoins ?? []));
        ConsoleLog.Info($"Game[{session.ConnectionId}] First Battle report (retail): 035B (seq {sequence}) with {records.Count} Armory " +
            $"record(s), the equipped first at slot 0, and {(progress?.OldCoins ?? []).Count} kind(s) of Old Coins.");
        return true;
    }

    /// <summary>The Armory records of 035B.</summary>
    public static IReadOnlyList<byte[]> ArmoryRecords(Character character, ClientWeaponCatalog weapons)
    {
        ArgumentNullException.ThrowIfNull(character);
        ArgumentNullException.ThrowIfNull(weapons);
        var records = new List<byte[]>();
        foreach (var instance in character.Weapons.OrderBy(item => item.Id == character.EquippedWeaponInstanceId ? 0 : 1).ThenBy(item => item.Id))
        {
            if (records.Count == MaximumArmoryRecords)
                break;
            if (!weapons.TryGetReleased(instance.CatalogId, out var definition))
                continue;
            byte[] record;
            try
            {
                record = ArmoryWireCodec.BuildRecord(1, new ArmoryRosterEntry(WeaponUsageRule.Project(WeaponUpgradeValues.Project(instance)), definition));
            }
            catch (ArgumentException)
            {
                continue;
            }
            record[0] = (byte)records.Count;
            records.Add(record);
        }
        return records;
    }

    public static byte[] BuildInventory(int sequence, ReadOnlySpan<byte> header, IReadOnlyList<byte[]> records, IReadOnlyList<OldCoinStack> coins)
    {
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(coins);
        if (header.Length != OfficerBonus.HeaderLength)
            throw new ArgumentException($"The header is {OfficerBonus.HeaderLength} bytes.", nameof(header));
        if (records.Count > MaximumArmoryRecords || records.Any(record => record is null || record.Length != ArmoryWireCodec.RecordLength) ||
            records.Select(record => record[0]).Distinct().Count() != records.Count || records.Any(record => record[0] >= MaximumArmoryRecords))
            throw new ArgumentException($"The Armory records are 44 bytes each, slots 0..{MaximumArmoryRecords - 1} once.", nameof(records));
        if (coins.Count > CharacterProgress.OldCoinKinds)
            throw new ArgumentException($"The Old Coins are at most {CharacterProgress.OldCoinKinds} kinds.", nameof(coins));
        var body = new List<byte>(SettlementCodec.InventoryBodyLength + records.Count * ArmoryWireCodec.RecordLength);
        body.AddRange(new byte[HeaderAt]);
        body.AddRange(header.ToArray());
        foreach (var record in records)
            body.AddRange(record);
        body.Add(SettlementCodec.ArmoryEnd);
        body.Add(0);
        body.AddRange(new byte[3]);
        body.AddRange(new byte[WardrobeParts * (1 + WardrobeRows * 8)]);
        body.AddRange(new byte[(GemSlots + ItemSlots) * 3 + 1]);
        for (var slot = 0; slot < CharacterProgress.OldCoinKinds; slot++)
        {
            var coin = slot < coins.Count ? coins[slot] : null;
            body.Add((byte)((coin?.CoinId ?? 0) >> 8));
            body.Add((byte)(coin?.CoinId ?? 0));
            body.Add((byte)(coin?.Count ?? 0));
        }
        if (body.Count != SettlementCodec.InventoryBodyLength + records.Count * ArmoryWireCodec.RecordLength)
            throw new InvalidOperationException($"The 035B body is {body.Count} bytes.");
        var packet = new byte[10 + body.Count];
        BinaryPrimitives.WriteUInt16BigEndian(packet, SettlementCodec.Inventory);
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(2), sequence);
        body.CopyTo(packet, 10);
        return packet;
    }

    private static GameProtocolResult Confirm(GameSessionContext session, byte[] packet, IGameRepository repository)
    {
        var sequence = Read32(packet, 2);
        var answer = BuildConfirmed(sequence);
        var length = packet.Length >= ConfirmHeaderLength ? BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(12)) : -1;
        Open? open = null;
        if (States.TryGetValue(session, out var state))
        {
            lock (state.Gate)
            {
                open = state.Report;
                state.Report = null;
            }
        }
        if (length < 0 || length > ConfirmBodyMaximum || packet.Length != ConfirmHeaderLength + length || open is not { InventorySent: true } ||
            // testing.progression retail: only the 857-byte body with the blob's token (wire 24..38, all 0 here) gives.
            Configuration.ProgressionRules.Retail && !SpoilsReport.IsConfirmBody(packet, SpoilsReport.FirstBattleToken))
        {
            ConsoleLog.Info($"Game[{session.ConnectionId}] First Battle report (retail): 035F (seq {sequence}, {packet.Length} bytes) " +
                $"{(open is null ? "without an open report" : "of a report without its 035B")}; answered {{seq, 0}}, nothing given.");
            return GameProtocolResult.One(answer);
        }
        var character = repository.GetCharacter(session.AccountId, session.CharacterId);
        var store = CharacterProgressStore.Of(repository);
        string outcome;
        var given = false;
        try
        {
            // The grade S gets the same coin as A: no S branch of its own in the report.
            var applied = character is null || store is null ? null : store.TryApplyReward(CharacterProgressIdentity.Of(character), ReportRewardKey,
                new RewardGrant { FirstBattleReportSettled = true, OldCoins = [new OldCoinStack(WangMangCoin, CoinCount)] });
            outcome = applied?.Outcome.ToString() ?? "no character or no progress records";
            given = applied?.Outcome == RewardOutcome.Applied;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            outcome = $"the storage failed ({exception.GetType().Name})";
        }
        var durability = given && character is not null ? Wear(session, repository, character) : "unchanged";
        ConsoleLog.Info($"Game[{session.ConnectionId}] First Battle report (retail): 035F (seq {sequence}): '{ReportRewardKey}' {outcome}, " +
            $"Wang Mang Coin x{CoinCount}, Durability {durability}; answered {{seq, 0}}, then 7602 of {HouseReminderSelector}.");
        var frame = new List<byte[]> { answer };
        if (session.OutstandingClientScript is null)
        {
            Own(session, HouseReminderSelector);
            frame.Add(ClientScriptArguments.BuildStartWithEntity(HouseReminderSelector, 1, GameWireCodec.PlayerEntityId));
            MarkReminder(session);
        }
        if (OwnIdentity(session, repository, 0) is { } identity)
            frame.Add(identity);
        return GameProtocolResult.Aggregate([.. frame]);
    }

    /// <summary>
    /// The equipped weapon's Temper Durability less |<see cref="DurabilityChange"/>| once, as the Durability window showed it (0 is read as
    /// full, the least kept is 1).
    /// </summary>
    private static string Wear(GameSessionContext session, IGameRepository repository, Character character)
    {
        var equipped = character.Weapons.FirstOrDefault(item => item.Id == character.EquippedWeaponInstanceId);
        if (equipped is null || repository is not IWeaponServiceRepository service)
            return "unchanged (no equipped weapon)";
        var before = equipped.TemperDurability == 0 ? WeaponInstance.MaximumDurability : equipped.TemperDurability;
        var after = (byte)Math.Max(1, before + DurabilityChange);
        try
        {
            var outcome = service.ApplyWeaponService(character.AccountId, character.Id, character.CreatedAt, equipped,
                equipped with { TemperDurability = after }, new WeaponServiceCharge(0, 0, []));
            return $"{before} -> {after} ({outcome.Outcome})";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ConsoleLog.Warning($"Game[{session.ConnectionId}] First Battle report (retail): the Durability of weapon {equipped.Id} not " +
                $"saved ({exception.GetType().Name}).");
            return "unchanged (the storage failed)";
        }
    }

    /// <summary>The scripts this way starts with 7602 itself: 5730185, 5730108, 5730205, 5730206, 5730207 and 5730221.</summary>
    public static bool StartedHere(int? selector) => selector is SuccessorSelector or OutdoorIntroductionWireCodec.InstructorSelector or
        RepeatedInstructorSelector or InstructorAfterS or InstructorAfterBelowS or HouseReminderSelector ||
        // testing.progression retail: the starts after quest 574 (5740204, 5740205, 5740209..5740218) as well (FlasksReport).
        Configuration.ProgressionRules.Retail && FlasksReport.StartedHere(selector) ||
        // testing.progression retail: the starts after quest 545 (5450205, 5450207, 5450208, the ruler's scenes) as well (BasesReport).
        Configuration.ProgressionRules.Retail && BasesReport.StartedHere(selector) ||
        // testing.progression retail: the starts of 546 (5460102, 5460202, 5460204, 5460206) as well (ItemsReport).
        Configuration.ProgressionRules.Retail && ItemsReport.StartedHere(selector) ||
        // testing.progression retail: Zuo Ci's gates (270152, 270161, 270108) as well (PlazaGates).
        Configuration.ProgressionRules.Retail && PlazaGates.StartedHere(selector);

    /// <summary>C2S 7605 {u32, u32}: the client refused or ended the script; bytes 6..9 hold the last one it accepted.</summary>
    private static void Refused(GameSessionContext session, int first, int script)
    {
        var outstanding = session.OutstandingClientScript;
        var own = StartedHere(outstanding);
        if (own)
            session.OutstandingClientScript = null;
        // Bytes 6..9 never name the refused start: the reward's offer goes with whichever start this 7605 ends.
        FirstBattleReward.Withdraw(session, $"C2S 7605 {{{first}, {script}}}");
        var again = outstanding == HouseReminderSelector && script != HouseReminderSelector;
        if (again && States.TryGetValue(session, out var state))
            lock (state.Gate)
                state.ReminderAgain = true;
        ConsoleLog.Warning($"Game[{session.ConnectionId}] 7605 {{{first}, the VM's script {script}}}: " +
            (own ? $"the start of {outstanding} gets no 1114" : $"no start of this way outstanding ({outstanding?.ToString() ?? "none"})") +
            (again ? $"; {HouseReminderSelector} goes again on the next 6819" : "") + "; no reply.");
    }

    /// <summary>A C2S GameSync (the scene's sync) or an S2C 680B (a scene staged): the offer of the reward panel stays behind.</summary>
    private static bool SceneChanges(byte[] request, GameProtocolResult response) =>
        request.Length == 10 && BinaryPrimitives.ReadUInt16BigEndian(request) == (ushort)GameOpcode.GameSync ||
        response.Frames.Any(frame => frame.Packets.Any(packet => packet.Length >= 2 &&
            BinaryPrimitives.ReadUInt16BigEndian(packet) == (ushort)GameOpcode.SceneTransition));

    private static void PanelOpened(GameSessionContext session)
    {
        // The reward's offer is taken only by the panel of the 7602 it went with (the outstanding start in its scene).
        FirstBattleReward.PanelOpened(session, session.OutstandingClientScript);
        if (session.OutstandingClientScript is InstructorAfterS or InstructorAfterBelowS)
        {
            ConsoleLog.Info($"Game[{session.ConnectionId}] Reward panel 035D of {session.OutstandingClientScript}: its completion is not " +
                "awaited (a panel closed before its windows sends no 1114).");
            session.OutstandingClientScript = null;
        }
        if (States.TryGetValue(session, out var state))
            lock (state.Gate)
                state.Report = null;
    }

    private static void Own(GameSessionContext session, int selector)
    {
        session.OutstandingClientScript = selector;
        session.StartedClientScripts.Add(selector);
    }

    private static CharacterProgress? ProgressOf(IGameRepository repository, GameSessionContext session)
    {
        try
        {
            return CharacterProgressStore.Of(repository)?.GetProgress(session.AccountId, session.CharacterId);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static int Read32(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadInt32BigEndian(bytes[offset..]);

    /// <summary>An opened report: the 035A's sequence and whether its 035B went.</summary>
    private sealed record Open(int Sequence, bool InventorySent);

    private sealed partial class SessionState
    {
        public readonly Lock Gate = new();
        public Open? Report;
        public bool ReminderSent, ReminderAgain;
    }
}
