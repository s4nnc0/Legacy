using System.Text;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;
using Legacy.Server.Protocol;

namespace Legacy.Server.Login;

public sealed class LoginProtocolProcessor
{
    private const int AuthenticationRejected = -32313;
    private const int NameUnavailable = -10308;
    private readonly IGameRepository _repository;
    private readonly LoginTicketRegistry _tickets;
    private readonly LoginWireCodec _wire;
    private readonly byte[] _manifestUrl;

    public LoginProtocolProcessor(
        IGameRepository repository,
        LoginTicketRegistry tickets,
        LoginWireCodec wire,
        LoginPresentation presentation)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _tickets = tickets ?? throw new ArgumentNullException(nameof(tickets));
        _wire = wire ?? throw new ArgumentNullException(nameof(wire));
        ArgumentNullException.ThrowIfNull(presentation);
        _manifestUrl = Encoding.ASCII.GetBytes(presentation.LauncherManifestUrl);
        if (_manifestUrl.Length is 0 or > 0x2000)
            throw new ArgumentException("Launcher manifest URL has an invalid encoded length.", nameof(presentation));
    }

    public byte[] Process(LoginSessionContext session, ReadOnlySpan<byte> packet)
    {
        ArgumentNullException.ThrowIfNull(session);
        var reader = new NetworkPacketReader(packet);
        if (!reader.TryReadUInt16(out var rawOpcode))
            throw new InvalidDataException("Login packet has no opcode.");
        var opcode = (LoginOpcode)rawOpcode;
        var response = opcode switch
        {
            LoginOpcode.ConnectionProbe => ProcessProbe(ref reader),
            LoginOpcode.AccountLogin => ProcessAccountLogin(session, ref reader),
            LoginOpcode.ServerList => ProcessServerList(session, ref reader),
            LoginOpcode.LoginNotice => ProcessNotice(session, ref reader),
            LoginOpcode.LauncherFileCheck => ProcessFileCheck(ref reader),
            LoginOpcode.LauncherVersionCheck => ProcessVersionCheck(ref reader),
            LoginOpcode.CharacterData => ProcessCharacterData(session, ref reader),
            LoginOpcode.CharacterSelection => ProcessCharacterSelection(session, ref reader),
            LoginOpcode.AlternateCharacterSelection => ProcessAlternateSelection(session, ref reader),
            LoginOpcode.CharacterListContinuation => ProcessContinuation(session, ref reader),
            LoginOpcode.CharacterCreation => ProcessCharacterCreation(session, ref reader),
            LoginOpcode.CharacterDeletion => ProcessCharacterDeletion(session, ref reader),
            LoginOpcode.CharacterNameCheck => ProcessNameCheck(session, ref reader),
            LoginOpcode.ClockSync => ProcessClockSync(ref reader),
            _ => throw new InvalidDataException($"Unsupported login opcode 0x{rawOpcode:X4}.")
        };
        if (reader.Remaining != 0)
            throw new InvalidDataException($"Login opcode 0x{rawOpcode:X4} left {reader.Remaining} unread bytes.");
        return response;
    }

    private byte[] ProcessProbe(ref NetworkPacketReader reader)
    {
        var sequence = ReadSequence(ref reader);
        return _wire.BuildConnectionProbe(sequence);
    }

    private byte[] ProcessAccountLogin(
        LoginSessionContext session,
        ref NetworkPacketReader reader)
    {
        var sequence = ReadSequence(ref reader);
        if (!reader.TryReadInt32(out _) ||
            !reader.TryReadNullTerminatedUtf8(128, out var username) ||
            !reader.TryReadNullTerminatedUtf8(256, out var password) ||
            !reader.TryReadUInt32(out _) ||
            !reader.TryReadUInt16(out _))
        {
            throw new InvalidDataException("Account-login request is truncated.");
        }

        var account = _repository.Authenticate(username, password);
        account ??= Legacy.Server.Game.TestPeriodAccounts.CreateOnFirstLogin(_repository, username, password);
        if (account is null)
        {
            session.AccountId = 0;
            session.EulaAccepted = false;
            session.AdvertisedSlotIds.Clear();
            return _wire.BuildAccountLogin(
                sequence,
                AuthenticationRejected,
                [],
                false,
                session.AdvertisedSlotIds);
        }

        session.AccountId = account.Id;
        session.EulaAccepted = account.EulaAccepted;
        return _wire.BuildAccountLogin(
            sequence,
            1,
            GetCharacters(account.Id),
            account.EulaAccepted,
            session.AdvertisedSlotIds);
    }

    private byte[] ProcessServerList(LoginSessionContext session, ref NetworkPacketReader reader)
    {
        return _wire.BuildServerList(ReadSequence(ref reader));
    }

    private byte[] ProcessNotice(LoginSessionContext session, ref NetworkPacketReader reader)
    {
        var sequence = ReadSequence(ref reader);
        if (!reader.TryReadByte(out _) ||
            !reader.TryReadInt32(out _) ||
            !reader.TryReadInt32(out _) ||
            !reader.TryReadInt32(out _))
        {
            throw new InvalidDataException("Login-notice request is truncated.");
        }
        return _wire.BuildNotice(sequence);
    }

    private byte[] ProcessFileCheck(ref NetworkPacketReader reader)
    {
        var sequence = ReadSequence(ref reader);
        if (!reader.TryReadByte(out var count) || count is 0 or > 63 || reader.Remaining != count * 8)
            throw new InvalidDataException("Launcher file-check request has an invalid record table.");
        var records = new (uint Product, uint File)[count];
        for (var index = 0; index < count; index++)
        {
            if (!reader.TryReadUInt32(out var product) || !reader.TryReadUInt32(out var file))
                throw new InvalidDataException("Launcher file-check record is truncated.");
            records[index] = (product, file);
        }
        var writer = Begin(LoginOpcode.LauncherFileCheck, sequence);
        writer.WriteInt32(0);
        writer.WriteByte(count);
        foreach (var record in records)
        {
            writer.WriteUInt32(record.Product);
            writer.WriteUInt32(record.File);
            writer.WriteUInt16(checked((ushort)_manifestUrl.Length));
            writer.WriteBytes(_manifestUrl);
        }
        return writer.ToArray();
    }

    private static byte[] ProcessVersionCheck(ref NetworkPacketReader reader)
    {
        var sequence = ReadSequence(ref reader);
        if (!reader.TryReadByte(out var count) || count == 0 || reader.Remaining != count * 12)
            throw new InvalidDataException("Launcher version-check request has an invalid record table.");
        var records = new (uint Product, uint Component)[count];
        for (var index = 0; index < count; index++)
        {
            if (!reader.TryReadUInt32(out var product) ||
                !reader.TryReadUInt32(out var component) ||
                !reader.TryReadUInt32(out _))
            {
                throw new InvalidDataException("Launcher version-check record is truncated.");
            }
            records[index] = (product, component);
        }
        var writer = Begin(LoginOpcode.LauncherVersionCheck, sequence);
        writer.WriteInt32(0);
        writer.WriteByte(count);
        foreach (var record in records)
        {
            writer.WriteUInt32(record.Product);
            writer.WriteUInt32(record.Component);
            writer.WriteNullTerminatedUtf8(string.Empty);
        }
        return writer.ToArray();
    }

    private byte[] ProcessCharacterData(LoginSessionContext session, ref NetworkPacketReader reader)
    {
        RequireAuthenticated(session);
        var sequence = ReadSequence(ref reader);
        _repository.SetEulaAccepted(session.AccountId);
        session.EulaAccepted = true;
        return _wire.BuildCharacterData(sequence, GetCharacters(session.AccountId));
    }

    private byte[] ProcessCharacterSelection(
        LoginSessionContext session,
        ref NetworkPacketReader reader)
    {
        RequireAuthenticated(session);
        var sequence = ReadSequence(ref reader);
        if (!reader.TryReadInt32(out var characterId) ||
            !reader.TryReadInt32(out var characterKey))
        {
            throw new InvalidDataException("Character-selection request is truncated.");
        }
        var owned = _repository.IsCharacterOwnedBy(session.AccountId, characterId);
        ConsoleLog.Info(
            $"Login[{session.ConnectionId}] character selection " +
            $"(Account: {session.AccountId}, Character: {characterId}, " +
            $"CharacterKey: 0x{characterKey:X8}, Owned: {owned}).");
        var token = owned
            ? _tickets.Issue(
                session.AccountId,
                characterId,
                session.RetireConnection).Token
            : [];
        return LoginWireCodec.BuildCharacterSelectionResult(
            LoginOpcode.CharacterSelection,
            sequence,
            owned ? 0 : -1,
            token);
    }

    private byte[] ProcessAlternateSelection(
        LoginSessionContext session,
        ref NetworkPacketReader reader)
    {
        RequireAuthenticated(session);
        var sequence = ReadSequence(ref reader);
        if (CreationKey.ByCharacterId) CreationKey.NoteSelection(session.ConnectionId, session.AccountId, reader.Unread);
        if (!reader.TryReadInt32(out var characterId) || !reader.TryReadInt32(out _))
            throw new InvalidDataException("Alternate character-selection request is truncated.");
        var owned = _repository.IsCharacterOwnedBy(session.AccountId, characterId);
        if (ServerListKeys.ByForce) ConsoleLog.Info($"Login[{session.ConnectionId}] new character selection 0x0209 (Account: {session.AccountId}, Character: {characterId}, Owned: {owned}; the client looks for the World Selection force among the 02:03 endpoint keys).");
        var token = owned
            ? _tickets.Issue(
                session.AccountId,
                characterId,
                session.RetireConnection).Token
            : [];
        return LoginWireCodec.BuildCharacterSelectionResult(
            LoginOpcode.AlternateCharacterSelection,
            sequence,
            owned ? 0 : -1,
            token);
    }

    private static byte[] ProcessContinuation(
        LoginSessionContext session,
        ref NetworkPacketReader reader)
    {
        RequireAuthenticated(session);
        return LoginWireCodec.BuildResult(
            LoginOpcode.CharacterListContinuation,
            ReadSequence(ref reader),
            0);
    }

    private byte[] ProcessCharacterCreation(
        LoginSessionContext session,
        ref NetworkPacketReader reader)
    {
        RequireAuthenticated(session);
        var sequence = ReadSequence(ref reader);
        if (!reader.TryReadInt32(out var selectedSlotId) ||
            !reader.TryReadUInt16(out var dataLength) ||
            dataLength != LoginWireCodec.CharacterCreationRecordLength ||
            !reader.TryReadBytes(dataLength, out var data))
        {
            throw new InvalidDataException("Character-creation request has an invalid record.");
        }

        var appearance = ParseAppearance(data, out var lastByte);
        // testing.characterNames client10 and testing.creationValidation retail: what the client's creation screen does not send ends here,
        // before the storage.
        if ((CharacterNames.On || CreationValidation.Active) &&
            CreationValidation.Refusal(session, appearance, lastByte, SameName.Serves(_repository)) is var refused and not 0)
            return LoginWireCodec.BuildCreationResult(sequence, refused, 0);
        // The 70-byte creation record carries 23 bytes the appearance parser steps over: 4 after the origin, then 14, then 5, plus one
        // trailing byte.
        ConsoleLog.Info(
            $"Login[{session.ConnectionId}] creation record ({data.Length} bytes): " +
            Convert.ToHexString(data));
        var occupied = GetCharacters(session.AccountId);
        var hasCapacity = occupied.Count < LoginWireCodec.CharacterSlotCount;
        if (CharacterSlots.Limited) hasCapacity = CharacterSlots.HasRoom(occupied.Count);
        if (CharacterSlots.Limited && !hasCapacity) ConsoleLog.Info(CharacterSlots.RefusalLine(session.ConnectionId, session.AccountId, occupied.Count));
        // testing.sameName retail: the name is taken only on its origin; refusal holds the client's own code of the reason.
        var sameName = SameName.Serves(_repository);
        var refusal = sameName ? SameName.Refusal(_repository, appearance) : 0;
        var nameAvailable = sameName ? refusal == 0 : _repository.IsCharacterNameAvailable(appearance.Name);
        var slotAvailable = hasCapacity &&
            (selectedSlotId == 0 ||
             (session.AdvertisedSlotIds.Contains(selectedSlotId) &&
              occupied.All(character => character.Id != selectedSlotId)));
        // testing.forceLabels kingdoms: the draft takes the force of World Selection's world 0, 5 / 7 / 9 (ForceLabels).
        if (ForceLabels.Active && !ForceLabels.Creatable(appearance.Force)) { ConsoleLog.Info(ForceLabels.RefusalLine(session.ConnectionId, session.AccountId, appearance.Force)); slotAvailable = false; }
        Character? created = null;
        if (slotAvailable && nameAvailable)
        {
            if (sameName) created = SameName.Create(_repository, session.AccountId, appearance, ref refusal); else
            if (CharacterSlots.Limited) created = _repository.CreateCharacter(session.AccountId, appearance, CharacterSlots.Limit); else
            created = _repository.CreateCharacter(
                session.AccountId,
                appearance,
                LoginWireCodec.CharacterSlotCount);
            created = Legacy.Server.Game.NewCharacterSetup.Apply(_repository, created);
            if (Legacy.Server.Configuration.ProgressionRules.Retail) created = Legacy.Server.Game.Scenario.CharacterProgressStart.Apply(_repository, created);
        }

        ConsoleLog.Info(
            $"Login[{session.ConnectionId}] character creation " +
            $"(Account: {session.AccountId}, SlotHandle: 0x{selectedSlotId:X8}, " +
            $"Name: {appearance.Name}, Origin: {appearance.Origin}, " +
            $"Occupied: {occupied.Count}/{LoginWireCodec.CharacterSlotCount}, " +
            $"SlotAvailable: {slotAvailable}, NameAvailable: {nameAvailable}, " +
            $"Created: {created is not null}{(sameName && refusal != 0 ? $", Refusal: {refusal}" : "")}).");
        return LoginWireCodec.BuildCreationResult(
            sequence,
            created is null ? (refusal != 0 ? refusal : nameAvailable ? -1 : NameUnavailable) : 0,
            created?.Id ?? 0);
    }

    private byte[] ProcessCharacterDeletion(
        LoginSessionContext session,
        ref NetworkPacketReader reader)
    {
        RequireAuthenticated(session);
        var sequence = ReadSequence(ref reader);
        if (!reader.TryReadInt32(out var characterId))
            throw new InvalidDataException("Character-deletion request is truncated.");
        var deleted = characterId is > 0 and < LoginWireCodec.EmptySlotIdBase &&
            _repository.DeleteCharacter(session.AccountId, characterId);
        // testing.guild retail: the character's guild is read again and its members are told (Guild.CharacterDeleted).
        if (deleted && Game.Guild.On) Game.Guild.CharacterDeleted(_repository, characterId);
        return LoginWireCodec.BuildResult(
            LoginOpcode.CharacterDeletion,
            sequence,
            deleted ? 0 : -1);
    }

    private byte[] ProcessNameCheck(LoginSessionContext session, ref NetworkPacketReader reader)
    {
        RequireAuthenticated(session);
        var sequence = ReadSequence(ref reader);
        if (!reader.TryReadNullTerminatedUtf8(31, out var name))
            throw new InvalidDataException("Character-name request is truncated.");
        // testing.characterNames client10: a name the client's own screen does not send, before the storage is asked.
        if (CharacterNames.On && CharacterNames.Refusal(session, name) is var refused and not 0) return LoginWireCodec.BuildNameCheckResult(sequence, refused);
        if (SameName.Serves(_repository)) return SameName.NameCheck(_repository, session, sequence, name);
        var available = _repository.IsCharacterNameAvailable(name);
        ConsoleLog.Info(
            $"Login[{session.ConnectionId}] character-name check " +
            $"(Name: {name}, Available: {available}).");
        return LoginWireCodec.BuildNameCheckResult(
            sequence,
            available ? 0 : NameUnavailable);
    }

    private static byte[] ProcessClockSync(ref NetworkPacketReader reader)
    {
        var sequence = ReadSequence(ref reader);
        if (!reader.TryReadInt32(out _))
            throw new InvalidDataException("Clock-sync request is truncated.");
        return LoginWireCodec.BuildClockSync(sequence, Environment.TickCount);
    }

    private static CharacterAppearance ParseAppearance(ReadOnlySpan<byte> data, out byte lastByte)
    {
        lastByte = 0;
        var reader = new NetworkPacketReader(data);
        if (!reader.TryReadFixedUtf8(31, out var name) ||
            !reader.TryReadInt16(out var origin) ||
            !reader.TryReadBytes(4, out var selection) ||
            !reader.TryReadBytes(14, out _) ||
            !reader.TryReadBytes(5, out _) ||
            !reader.TryReadByte(out var gender) ||
            !reader.TryReadByte(out var bodyType) ||
            !reader.TryReadInt16(out var face) ||
            !reader.TryReadInt16(out var hairstyle) ||
            !reader.TryReadByte(out var personality) ||
            !reader.TryReadInt16(out var skinColor) ||
            !reader.TryReadInt16(out var hairColor) ||
            !reader.TryReadInt16(out var eyeColor) ||
            !reader.TryReadByte(out lastByte) ||
            reader.Remaining != 0)
        {
            throw new InvalidDataException("Character appearance record is malformed.");
        }
        if (gender > 1)
            throw new InvalidDataException("Character gender is outside the client range.");
        return new CharacterAppearance(
            name,
            origin,
            gender,
            bodyType,
            face,
            hairstyle,
            personality,
            skinColor,
            hairColor,
            eyeColor)
        {
            Force = selection[0]
        };
    }

    private IReadOnlyList<Character> GetCharacters(int accountId)
        => _repository.GetCharacters(accountId)
            .OrderBy(character => character.Id)
            .TakeLast(LoginWireCodec.CharacterSlotCount)
            .ToArray();

    private static int ReadSequence(ref NetworkPacketReader reader)
        => reader.TryReadInt32(out var sequence)
            ? sequence
            : throw new InvalidDataException("Login packet has no sequence number.");

    private static void RequireAuthenticated(LoginSessionContext session)
    {
        if (session.AccountId <= 0)
            throw new InvalidDataException("Login operation requires an authenticated account.");
    }

    private static NetworkPacketWriter Begin(LoginOpcode opcode, int sequence)
    {
        var writer = new NetworkPacketWriter();
        LoginWireCodec.WriteOpcode(writer, opcode);
        writer.WriteInt32(sequence);
        return writer;
    }
}
