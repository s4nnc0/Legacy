using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;
using Legacy.Server.Protocol;
using Legacy.Server.World;

namespace Legacy.Server.Game;

/// <summary>The Beautician's Beauty Treatment and Make-up.</summary>
public static class CityBeautician
{
    public const ushort BeautyTreatment = CityNpcMenus.BeautyTreatment;
    public const ushort MakeUp = CityNpcMenus.MakeUp;
    public const ushort BeautyRequest = 0x033E;
    public const ushort EditorOpen = 0x0B0D;
    public const ushort EditorLeave = 0x0B0E;
    public const ushort EditorLeaveAfterChange = 0x0B0F;
    public const byte BeautySceneType = 0x22;
    public const int FeatureCount = 11;
    public const long FeaturePrice = 0;

    private sealed record Visit(WorldSnapshot World, int Account, int Character, int MarketKey, int Beautician, bool InEditor);

    private static readonly ConditionalWeakTable<GameSessionContext, Visit> Visits = new();

    public static int BeautySceneOf(int marketKey) => (marketKey & 0x00FFFF00) | BeautySceneType;

    public static bool InEditor(GameSessionContext session) => Visits.TryGetValue(session, out var visit) && visit.InEditor;

    public static bool TryProcess(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (packet.Length < 6 || session.AccountId <= 0 || session.CharacterId <= 0)
            return false;
        var opcode = BinaryPrimitives.ReadUInt16BigEndian(packet);
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        if (Visits.TryGetValue(session, out var visit) && visit.InEditor)
        {
            if (!ReferenceEquals(visit.World, world) || visit.Account != session.AccountId || visit.Character != session.CharacterId)
            {
                Visits.Remove(session);
                return false;
            }
            return TryEditor(session, packet, opcode, sequence, visit, world, repository, out result);
        }
        if (packet.Length == 13 && opcode == (ushort)GameOpcode.SceneTaskData)
            return TryRow(session, packet, sequence, world, repository, out result);
        if (packet.Length == 13 && opcode == (ushort)GameOpcode.SceneTaskAction && visit is not null &&
            BinaryPrimitives.ReadUInt16BigEndian(packet[6..]) == BeautyTreatment && packet[8] == 2 &&
            BinaryPrimitives.ReadInt32BigEndian(packet[9..]) == visit.Beautician && session.CurrentSceneKey == visit.MarketKey &&
            session.PendingSceneKey == 0 && ReferenceEquals(visit.World, world) && visit.Character == session.CharacterId)
        {
            Visits.AddOrUpdate(session, visit with { InEditor = true });
            session.ClickMenuOpen = false;
            ConsoleLog.Info($"Game[{session.ConnectionId}] Beautician 0x{visit.Beautician:X8}: Beauty Treatment, editor scene 0x{BeautySceneOf(visit.MarketKey):X8}.");
            result = new([GameOutboundFrame.Aggregate(BuildTaskAck(sequence, BeautyTreatment), BuildSceneChange(BeautySceneOf(visit.MarketKey)))]);
            return true;
        }
        return false;
    }

    private static bool TryRow(GameSessionContext session, ReadOnlySpan<byte> packet, int sequence, WorldSnapshot world,
        IGameRepository repository, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        var task = BinaryPrimitives.ReadUInt16BigEndian(packet[6..]);
        var target = BinaryPrimitives.ReadInt32BigEndian(packet[9..]);
        if (task is not (BeautyTreatment or MakeUp) ||
            !CityMarketServices.IsOpenRow(session, world, target, task, CityNpcRoster.BeauticianRole))
            return false;
        if (task == BeautyTreatment)
        {
            Visits.AddOrUpdate(session, new Visit(world, session.AccountId, session.CharacterId, session.CurrentSceneKey, target, false));
            result = GameProtocolResult.One(BuildBeautyRow(sequence));
            ConsoleLog.Info($"Game[{session.ConnectionId}] Beautician 0x{target:X8}: Beauty Treatment row.");
            return true;
        }
        var gold = repository is ICharacterEconomyRepository economies &&
                   economies.GetEconomy(session.AccountId, session.CharacterId) is { } economy ? economy.Gold : 0;
        result = GameProtocolResult.One(BuildMakeUpRow(sequence, gold));
        ConsoleLog.Info($"Game[{session.ConnectionId}] Beautician 0x{target:X8}: Make-up row, no saved appearance record.");
        return true;
    }

    private static bool TryEditor(GameSessionContext session, ReadOnlySpan<byte> packet, ushort opcode, int sequence, Visit visit,
        WorldSnapshot world, IGameRepository repository, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        switch (opcode)
        {
            case EditorOpen when packet.Length == 6:
                result = GameProtocolResult.One(BuildResult(EditorOpen, sequence, 0));
                ConsoleLog.Info($"Game[{session.ConnectionId}] Beauty editor: 0B0D.");
                return true;
            case BeautyRequest when packet.Length >= 9 && BinaryPrimitives.ReadUInt16BigEndian(packet[6..]) == BeautyTreatment:
                return TryBeauty(session, packet, sequence, visit, repository, out result);
            case EditorLeave or EditorLeaveAfterChange when packet.Length == 6:
            {
                Visits.Remove(session);
                if (!world.TryGetScene(visit.MarketKey, out var market))
                    return false;
                var npc = CityNpcRoster.ForScene(visit.MarketKey).FirstOrDefault(candidate => candidate.EntityId == visit.Beautician);
                var spawn = npc is null
                    ? market.Spawn
                    : Front(npc);
                session.PendingSceneKey = market.Key;
                session.PendingSpawn = spawn;
                ConsoleLog.Info($"Game[{session.ConnectionId}] Beauty editor: 0x{opcode:X4}, back to {market.Id} ({spawn.X}, {spawn.Z}).");
                result = GameProtocolResult.One(BuildSceneChange(market.Key));
                return true;
            }
            default:
                ConsoleLog.Info($"Game[{session.ConnectionId}] Beauty editor: 0x{opcode:X4} ({packet.Length} bytes) left to the existing handlers.");
                return false;
        }
    }

    private static bool TryBeauty(GameSessionContext session, ReadOnlySpan<byte> packet, int sequence, Visit visit,
        IGameRepository repository, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        var kind = packet[8];
        var character = repository.GetCharacter(session.AccountId, session.CharacterId);
        var economy = repository is ICharacterEconomyRepository economies ? economies.GetEconomy(session.AccountId, session.CharacterId) : null;
        if (character is null || economy is null || repository is not ICharacterAppearanceRepository appearances)
            return false;
        if (kind == 0 && packet.Length == 9)
        {
            result = GameProtocolResult.One(BuildEditorData(sequence, economy.LegacyPoints, character.Gender));
            ConsoleLog.Info($"Game[{session.ConnectionId}] Beauty editor: data, {economy.LegacyPoints} Legacy Points, price {FeaturePrice} per feature, " +
                $"{CityBeauticianOptions.For(character.Gender).Count} options.");
            return true;
        }
        if (kind != 1 || packet.Length != 10 + 4 * FeatureCount)
            return false;
        var save = packet[9] != 0;
        var codes = new int[FeatureCount];
        for (var i = 0; i < FeatureCount; i++)
            codes[i] = BinaryPrimitives.ReadInt32BigEndian(packet[(10 + 4 * i)..]);
        if (!TryDecode(character, codes, out var change))
        {
            result = GameProtocolResult.One(BuildApplyResult(sequence, -1));
            ConsoleLog.Warning($"Game[{session.ConnectionId}] Beauty editor: codes {string.Join(",", codes)} refused.");
            return true;
        }
        var cost = FeaturePrice * ChangedFeatures(character, change);
        var outcome = appearances.ChangeAppearance(session.AccountId, session.CharacterId, character.CreatedAt, change, cost, save);
        result = GameProtocolResult.One(BuildApplyResult(sequence, outcome.Outcome == AppearanceChangeOutcome.Changed ? 0 : -1));
        ConsoleLog.Info($"Game[{session.ConnectionId}] Beauty editor: apply {string.Join(",", codes)} save={save} cost={cost}: {outcome.Outcome}.");
        return true;
    }

    public static bool TryDecode(Character character, IReadOnlyList<int> codes, out AppearanceChange change)
    {
        ArgumentNullException.ThrowIfNull(character);
        ArgumentNullException.ThrowIfNull(codes);
        change = null!;
        if (codes.Count != FeatureCount) return false;
        // testing.creationValidation retail: only the options offered and the client's own colours (SafeLook.Takes).
        if (!SafeLook.Takes(character.Gender, codes)) return false;
        var present = new[]
        {
            (character.Gender + 10) * 1000 + character.Personality, (character.Gender + 20) * 1000 + character.BodyType,
            (character.Gender + 30) * 1000 + character.Face / 100, (character.Gender + 40) * 1000 + character.Face % 100,
            (character.Gender + 50) * 1000 + character.Hairstyle,
        };
        for (var feature = 1; feature <= 5; feature++)
            if (codes[feature] != present[feature - 1] && !CityBeauticianOptions.IsOffered(character.Gender, codes[feature]))
                return false;
        int Part(int code, int group) => code - (character.Gender + group) * 1000;
        var personality = Part(codes[1], 10);
        var body = Part(codes[2], 20);
        var faceBase = Part(codes[3], 30);
        var faceVariant = Part(codes[4], 40);
        var hairstyle = Part(codes[5], 50);
        if (personality is < 0 or > 255 || body is < 0 or > 255 || faceBase is < 0 or > 326 || faceVariant is < 0 or > 99 ||
            hairstyle is < 0 or > 999 || codes[6] is < 0 or > short.MaxValue || codes[7] is < 0 or > short.MaxValue ||
            codes[8] is < 0 or > short.MaxValue)
            return false;
        change = new AppearanceChange((byte)body, (short)(faceBase * 100 + faceVariant), (short)hairstyle, (byte)personality,
            (short)codes[7], (short)codes[6], (short)codes[8]);
        return true;
    }

    public static int ChangedFeatures(Character character, AppearanceChange change)
    {
        ArgumentNullException.ThrowIfNull(character);
        ArgumentNullException.ThrowIfNull(change);
        return new[]
        {
            character.Personality != change.Personality, character.BodyType != change.BodyType,
            character.Face / 100 != change.Face / 100, character.Face % 100 != change.Face % 100,
            character.Hairstyle != change.Hairstyle, character.HairColor != change.HairColor,
            character.SkinColor != change.SkinColor, character.EyeColor != change.EyeColor,
        }.Count(changed => changed);
    }

    private static SceneSpawn Front(CityNpc npc)
    {
        var radians = ((sbyte)npc.Heading * 2) * Math.PI / 180.0;
        var x = (short)Math.Round(npc.X - Math.Sin(radians) * 60);
        var z = (short)Math.Round(npc.Z + Math.Cos(radians) * 60);
        return new SceneSpawn(x, z, CityNpcRoster.GroundSnapHeight, CityNpcRoster.HeadingToward(x, z, npc.X, npc.Z));
    }

    public static byte[] BuildBeautyRow(int sequence) => TaskData(sequence, BeautyTreatment, [0]);

    public static byte[] BuildMakeUpRow(int sequence, long gold)
    {
        var body = new byte[9];
        BinaryPrimitives.WriteUInt32BigEndian(body, (uint)Math.Clamp(gold, 0, int.MaxValue));
        return TaskData(sequence, MakeUp, body);
    }

    /// <summary>0A03 385: sequence, result 0, task.</summary>
    public static byte[] BuildTaskAck(int sequence, ushort task)
    {
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, GameOpcode.SceneTaskAction);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        writer.WriteUInt16(task);
        return writer.ToArray();
    }

    /// <summary>680B: scene key and result 0; keys whose top byte is not 1 or 4 carry no data.</summary>
    public static byte[] BuildSceneChange(int sceneKey)
    {
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, GameOpcode.SceneTransition);
        writer.WriteInt32(sceneKey);
        writer.WriteInt32(0);
        return writer.ToArray();
    }

    public static byte[] BuildResult(ushort opcode, int sequence, int resultCode)
    {
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(opcode);
        writer.WriteInt32(sequence);
        writer.WriteInt32(resultCode);
        return writer.ToArray();
    }

    /// <summary>033E 385 kind 0: u32 Legacy Points, 11 u32 prices, u32 count, the option codes, u8 flag 0.</summary>
    public static byte[] BuildEditorData(int sequence, long legacyPoints, byte gender)
    {
        var writer = BeautyHeader(sequence, 0, 0);
        writer.WriteUInt32((uint)Math.Clamp(legacyPoints, 0, int.MaxValue));
        for (var i = 0; i < FeatureCount; i++)
            writer.WriteUInt32(i == 0 ? 0u : (uint)FeaturePrice);
        var options = CityBeauticianOptions.For(gender);
        writer.WriteUInt32((uint)options.Count);
        foreach (var code in options)
            writer.WriteUInt32((uint)code);
        writer.WriteByte(0);
        return writer.ToArray();
    }

    /// <summary>033E 385 kind 1: u32; the result decides the editor's message.</summary>
    public static byte[] BuildApplyResult(int sequence, int resultCode)
    {
        var writer = BeautyHeader(sequence, resultCode, 1);
        writer.WriteUInt32(0);
        return writer.ToArray();
    }

    private static NetworkPacketWriter BeautyHeader(int sequence, int resultCode, byte kind)
    {
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16(BeautyRequest);
        writer.WriteInt32(sequence);
        writer.WriteInt32(resultCode);
        writer.WriteUInt16(BeautyTreatment);
        writer.WriteByte(kind);
        return writer;
    }

    private static byte[] TaskData(int sequence, ushort task, byte[] body)
    {
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, GameOpcode.SceneTaskData);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        writer.WriteUInt16(task);
        writer.WriteBytes(body);
        return writer.ToArray();
    }
}
