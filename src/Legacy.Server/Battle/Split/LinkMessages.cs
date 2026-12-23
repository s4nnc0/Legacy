using System.Text.Json.Serialization;

namespace Legacy.Server.Battle.Split;

/// <summary>Battle to town, first frame of every connection: a fresh nonce the town signs, and the Battle contract.</summary>
public sealed record ChallengeMessage(byte[] Nonce, Guid BattleEpoch, int Major, int Minor, string SchemaHash, long LinkGen);

/// <summary>Town to Battle, answer to <see cref="ChallengeMessage"/>.</summary>
public sealed record HelloMessage(byte[] Mac, byte[] Nonce, Guid GameEpoch, Guid? StorageIdentity, Guid Mvid, int Major,
    int Minor, string SchemaHash, string Fingerprint, Dictionary<string, string> Parts);

/// <summary>Battle to town, the end of the handshake.</summary>
public sealed record WelcomeMessage(byte[] Mac, Guid BattleEpoch, Guid Mvid, string Fingerprint,
    Dictionary<string, string> Parts, LinkMode Mode, string? Reason, LiveEntry[] Live, long LinkGen);

/// <summary>Battle to town: the handshake failed; the connection closes after it.</summary>
public sealed record HandshakeRefusedMessage(string Reason);

/// <summary>Town to Battle, every second.</summary>
public sealed record PingMessage(long Tick);

/// <summary>Battle to town, the answer to every <see cref="PingMessage"/>.</summary>
public sealed record PongMessage(long Echo, LinkHealth Health);

/// <summary>Battle to town, every 5 s and whenever accepting or wedged changes.</summary>
public sealed record StatusMessage(LinkHealth Health);

/// <summary>The receipt of an outbox message that needs only an acknowledgement.</summary>
public sealed record AckMessage(LinkType Of, string Key);

/// <summary>The refusal of a request (a match or Campaign battle that is not created there).</summary>
public sealed record RefusedMessage(Guid Id, string Reason);

/// <summary>
/// Battle to town: the Game connection that launched a seat is to be retired (the client leaves substate 0xB when that connection closes).
/// </summary>
public sealed record RetireSourceMessage(Guid GameEpoch, int AccountId, int CharacterId, int RoomId,
    long SourceConnectionId, long Generation);

/// <summary>
/// Town to Battle, the answer to <see cref="RetireSourceMessage"/>: Done with the reason retired, gone or epochGone, or not done with
/// mismatch or error.
/// </summary>
public sealed record RetiredMessage(Guid GameEpoch, long SourceConnectionId, long Generation, bool Done, string Reason);

/// <summary>The serialization of every link message (System.Text.Json source generation, no reflection at run time).</summary>
[JsonSourceGenerationOptions(WriteIndented = false, DefaultIgnoreCondition = JsonIgnoreCondition.Never)]
[JsonSerializable(typeof(ChallengeMessage))]
[JsonSerializable(typeof(HelloMessage))]
[JsonSerializable(typeof(WelcomeMessage))]
[JsonSerializable(typeof(HandshakeRefusedMessage))]
[JsonSerializable(typeof(PingMessage))]
[JsonSerializable(typeof(PongMessage))]
[JsonSerializable(typeof(StatusMessage))]
[JsonSerializable(typeof(AckMessage))]
[JsonSerializable(typeof(RefusedMessage))]
[JsonSerializable(typeof(RetireSourceMessage))]
[JsonSerializable(typeof(RetiredMessage))]
[JsonSerializable(typeof(LinkSpillRecord))]
public sealed partial class LinkJsonContext : JsonSerializerContext;

/// <summary>One line of a spill file.</summary>
public sealed record LinkSpillRecord(string Kind, Guid? StorageIdentity, LinkType Type, string? Key, long AtUnixMs,
    byte[]? Payload, LinkConfirm Required);
