using System.Buffers.Binary;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;

namespace Legacy.Server.Battle;

/// <summary>The Battle connection of an Arena player: the requests that differ from the tutorial and the Campaign battle.</summary>
public static class ArenaBattleProtocol
{
    private static byte[] _weaponRows = [];
    private const int WeaponRowLength = 30;
    private const int WeaponLifeOffset = 20;

    /// <summary>The weapon rows of LoadData/4002/00000002.bin, for each player's maximum Life.</summary>
    public static void Load(string clientRoot)
    {
        var path = Path.Combine(clientRoot, "LoadData", "4002", "00000002.bin");
        if (!File.Exists(path)) return;
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length < 4) return;
        var count = BinaryPrimitives.ReadInt32LittleEndian(bytes);
        if (count <= 0 || bytes.Length < 4 + count * WeaponRowLength - 1) return;
        _weaponRows = bytes[4..];
    }

    public static ushort LifeOf(ushort weapon)
    {
        var offset = weapon * WeaponRowLength + WeaponLifeOffset;
        return offset < _weaponRows.Length && _weaponRows[offset] != 0 ? _weaponRows[offset] : TutorialPlayerHealth.NativeMaximum;
    }

    public static bool TryProcess(BattleSessionContext session, ReadOnlySpan<byte> packet, IGameRepository repository,
        ClientWeaponCatalog weapons, GameReturnRegistry returns, out BattleProtocolResult result)
    {
        result = BattleProtocolResult.None;
        if (packet.IsEmpty || session.Admission is not { } admission ||
            !ArenaBattleRegistry.TryGet(admission, out var match, out var participant))
            return false;
        if (packet[0] == 0x65)
        {
            if (!ClientWorldEventCodec.TryReadEnvelope(packet, out var sequence, out var tick, out var payload))
                match.NoteDroppedReport(participant, 0);
            else if (!ClientWorldEventCodec.TryReadOrderedEvents(payload, out var observations))
                match.NoteDroppedReport(participant, 1);
            else if (!session.TryAcceptWorldEvent(sequence, tick, out _))
                match.NoteDroppedReport(participant, 2);
            else
                result = BattleProtocolResult.Many(match.Report(participant, sequence, tick, payload, observations));
            // testing.battleTell live: the place's first report and what it wrote to itself (Game.BattleTell.Seats.cs).
            if (Game.BattleTell.Live) Game.BattleTell.Heard(session, match, participant, match.TakeOwnTells(participant), repository);
            return true;
        }
        // 02:03 while loading: sequence and participant index, which is 0 only for the first participant.
        if (packet.Length == 10 && BinaryPrimitives.ReadUInt16BigEndian(packet) == (ushort)BattleOpcode.ResourceBatch)
        {
            var index = BinaryPrimitives.ReadInt32BigEndian(packet[6..]);
            if (index == participant)
                session.TryAcceptResourceBatch(BinaryPrimitives.ReadInt32BigEndian(packet[2..]));
            // The camera, the own 02:04 row and the portraits follow that index too.
            else if (Login.CreationKey.ByCharacterId)
                ConsoleLog.Warning(Login.CreationKey.ParticipantWarning(session.ConnectionId, match.Id, index, participant));
            else
                ConsoleLog.Warning($"Battle[{session.ConnectionId}] Arena match {match.Id}: 02:03 names participant {index}, " +
                    $"the seat is {participant}; ignored.");
            return true;
        }
        if (packet.Length != 6)
            return false;
        var opcode = (BattleOpcode)BinaryPrimitives.ReadUInt16BigEndian(packet);
        var requestId = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        switch (opcode)
        {
            case BattleOpcode.Bootstrap:
                if (!session.TryAdvance(BattleSessionPhase.Ready, BattleSessionPhase.Bootstrapped, requestId))
                    return true;
                result = Bootstrap(session, admission, match, participant, requestId, repository, weapons, returns);
                // testing.loadingRows ready: the players who loaded before this seat, 64:05 after its 02:06 (LoadingRows.cs).
                if (LoadingRows.On) result = LoadingRows.AfterBootstrap(result, match, participant, session);
                return true;
            case BattleOpcode.StageInitialization:
                if (session.TryAdvance(BattleSessionPhase.ResourcesCommitted, BattleSessionPhase.StagePresented, requestId) &&
                    session.TryInitializeTutorialState())
                    result = BattleProtocolResult.Many(CampaignBattleCodec.BuildOpening());
                return true;
            case BattleOpcode.StageInitializationComplete:
                if (session.Phase == BattleSessionPhase.StagePresented)
                    result = BattleProtocolResult.Many(match.Populate(participant, requestId));
                return true;
            default:
                return false;
        }
    }

    /// <summary>The participant records of a match's bootstrap.</summary>
    internal static List<ArenaBattleCodec.Entry> EntriesOf(ArenaMatch match, IGameRepository repository, ClientWeaponCatalog weapons)
    {
        if (match.Participants.All(player => player.Loadout is not null))
            return match.Participants.Select(player => new ArenaBattleCodec.Entry(player, player.Loadout!.Character, player.Loadout.Weapon))
                .ToList();
        var entries = new List<ArenaBattleCodec.Entry>();
        foreach (var player in match.Participants)
        {
            var character = repository.GetCharacter(player.AccountId, player.CharacterId)
                ?? throw new InvalidDataException("An Arena participant no longer exists.");
            var weaponId = character.WeaponId == 0 ? CharacterDefaults.FirstBattleStarterWeaponCatalogId : character.WeaponId;
            entries.Add(new ArenaBattleCodec.Entry(player, character with { WeaponId = weaponId }, weapons.GetRequired(weaponId)));
        }
        return entries;
    }

    private static BattleProtocolResult Bootstrap(BattleSessionContext session, BattleAdmission admission, ArenaMatch match,
        int participant, int requestId, IGameRepository repository, ClientWeaponCatalog weapons, GameReturnRegistry returns)
    {
        var entries = EntriesOf(match, repository, weapons);
        var own = entries.Single(entry => entry.Participant.Index == participant);
        var firstForce = entries.FirstOrDefault(entry => entry.Participant.Team == 0)?.Character.Force ?? own.Character.Force;
        var secondForce = entries.FirstOrDefault(entry => entry.Participant.Team == 1)?.Character.Force ?? firstForce;
        if (match.Rules.RoomForces is not null) (firstForce, secondForce) = ArenaMatch.RoomForcesFor(match.Rules, entries, firstForce, secondForce);
        if (!match.TryBind(participant, session, repository, returns))
            throw new InvalidDataException("The Arena seat is already taken.");
        match.UseMusou(participant, BattleMusouCatalog.ForWeapon(own.Weapon.CatalogId, own.Character.Gender));
        if (match.NpcStatsOn) match.NoteNpcForces(firstForce, secondForce, entries);
        match.SeedStartItems(participant);
        ConsoleLog.Info($"Battle[{session.ConnectionId}] Arena match {match.Id}: room 0x{match.RoomId:X8}, participant {participant} " +
            $"(team {participant % 2}, {own.Character.Name}, weapon {own.Weapon.CatalogId}, Life {LifeOf(own.Weapon.CatalogId)}) of " +
            $"{entries.Count}; {match.Rules.Name}: mode {match.Rules.Mode}, map {match.Rules.Map}, variant {match.Rules.Variant}, " +
            $"{match.Rules.TimeLimitSeconds / 60} min, {match.Rules.Bases.Count} bases, Forces {firstForce}/{secondForce}.");
        if (match.WeatherStamped) return BattleProtocolResult.Bootstrap(match.StampWeather(
            ArenaBattleCodec.BuildBootstrap(requestId, entries, firstForce, secondForce, match.Objects, match.Rules)), admission);
        return BattleProtocolResult.Bootstrap(
            ArenaBattleCodec.BuildBootstrap(requestId, entries, firstForce, secondForce, match.Objects, match.Rules), admission);
    }
}
