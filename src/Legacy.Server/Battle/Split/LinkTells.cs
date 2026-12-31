using System.Text.Json.Serialization;
using Legacy.Server.Game;
using Legacy.Server.Persistence;

namespace Legacy.Server.Battle.Split;

/// <summary>Town to Battle: a line for the character's place, at most once by its number; number 0 is a line without an answer.</summary>
public sealed record TellShowMessage(long Id, int AccountId, int CharacterId, int TellerAccountId, int TellerCharacterId, byte[] Label, byte[] Text);

/// <summary>Battle to town, the answer to a <see cref="TellShowMessage"/> with a number.</summary>
public sealed record TellShownMessage(long Id, int CharacterId, bool Shown);

/// <summary>Battle to town: the character has appeared in a battle there.</summary>
public sealed record TellReadyMessage(int AccountId, int CharacterId);

/// <summary>
/// Battle to town: a line of the character to its own place, and the last one outside whose line it was shown (0: nobody).
/// </summary>
public sealed record TellSpokenMessage(int AccountId, int CharacterId, int LastAccountId, int LastCharacterId, byte[] LastLabel, byte[] Text);

/// <summary>The serialization of the tell messages.</summary>
[JsonSourceGenerationOptions(WriteIndented = false, DefaultIgnoreCondition = JsonIgnoreCondition.Never)]
[JsonSerializable(typeof(TellShowMessage))]
[JsonSerializable(typeof(TellShownMessage))]
[JsonSerializable(typeof(TellReadyMessage))]
[JsonSerializable(typeof(TellSpokenMessage))]
public sealed partial class LinkTellJsonContext : JsonSerializerContext;

/// <summary>The tells into and out of the battles of the Battle process (testing.battleTell live, <see cref="BattleTell"/>).</summary>
internal static class LinkTells
{
    public const LinkType ShowType = (LinkType)0x2C, ShownType = (LinkType)0x2D, ReadyType = (LinkType)0x2E, SpokenType = (LinkType)0x2F;

    /// <summary>The bytes of a text that crosses: the longest one of the town's tell; a battle's own field is shorter.</summary>
    public const int TextBytes = TownChat.TextBytes;

    /// <summary>The bytes of a name that crosses.</summary>
    public const int LabelBytes = BattleTellText.LabelBytes;

    private static LinkClient? _town;
    private static LinkServer? _battle;
    private static IGameRepository? _repository;

    /// <summary>Whether the battles of this process belong to a town at the other end of the link.</summary>
    public static bool InBattleProcess => Volatile.Read(ref _battle) is not null;

    /// <summary>The storage whose names a line out of a battle is looked up by.</summary>
    public static void UseRepository(IGameRepository repository) => Volatile.Write(ref _repository, repository);

    /// <summary>The town's end: the answers and the lines of the Battle process, on the reader of the link.</summary>
    public static void InstallTown(LinkClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        client.Route(ShownType, static inbound =>
        {
            var message = inbound.Read(LinkTellJsonContext.Default.TellShownMessage);
            BattleTell.Answered(message.CharacterId, message.Id, message.Shown);
        });
        client.Route(ReadyType, static inbound => BattleTell.Appeared(inbound.Read(LinkTellJsonContext.Default.TellReadyMessage).CharacterId));
        client.Route(SpokenType, static inbound =>
        {
            var message = inbound.Read(LinkTellJsonContext.Default.TellSpokenMessage);
            Check(message.CharacterId, message.LastLabel, message.Text);
            if (message.Text.Length == 0)
                return;
            var last = message.LastCharacterId > 0 ? new TellOutsider(message.LastAccountId, message.LastCharacterId, message.LastLabel) : null;
            if (Volatile.Read(ref _repository) is not { } repository ||
                !BattleTell.Said(new BattleTell.SaidLine(message.AccountId, message.CharacterId, last, message.Text, repository)))
                BattleTell.RefuseUnsaid(message.AccountId, message.CharacterId, last, message.Text);
        });
        Volatile.Write(ref _town, client);
    }

    /// <summary>The Battle process's end: a line is shown on the reader of the link (a push into a queue, no wait) and answered.</summary>
    public static void InstallBattle(LinkServer server)
    {
        ArgumentNullException.ThrowIfNull(server);
        server.Route(ShowType, static inbound =>
        {
            var message = inbound.Read(LinkTellJsonContext.Default.TellShowMessage);
            Check(message.CharacterId, message.Label, message.Text);
            var teller = message.TellerCharacterId > 0 ? new TellOutsider(message.TellerAccountId, message.TellerCharacterId, message.Label) : null;
            var shown = BattleTell.ShowHere(message.AccountId, message.CharacterId, inbound.PeerEpoch, message.Id, teller, message.Label, message.Text);
            if (message.Id != 0)
                inbound.Reply(ShownType, new TellShownMessage(message.Id, message.CharacterId, shown), LinkTellJsonContext.Default.TellShownMessage);
        });
        Volatile.Write(ref _battle, server);
    }

    /// <summary>Town: hands a line to the Battle process; false when no live link takes it now.</summary>
    public static bool Show(int accountId, int characterId, BattleTell.BattleLine line) =>
        Volatile.Read(ref _town) is { } client && client.TrySend(ShowType, new TellShowMessage(line.Id, accountId, characterId,
            line.TellerAccountId, line.TellerCharacterId, line.Label, line.Text), LinkTellJsonContext.Default.TellShowMessage);

    /// <summary>Battle: the character has appeared; the lines the town keeps for it may come.</summary>
    public static bool Ready(int accountId, int characterId) =>
        Volatile.Read(ref _battle) is { } server &&
        server.TrySend(ReadyType, new TellReadyMessage(accountId, characterId), LinkTellJsonContext.Default.TellReadyMessage);

    /// <summary>Battle: a line of a place to itself goes to the town; false when no live link takes it now.</summary>
    public static bool Spoken(int accountId, int characterId, TellOutsider? last, byte[] text) =>
        Volatile.Read(ref _battle) is { } server &&
        server.TrySend(SpokenType, new TellSpokenMessage(accountId, characterId, last?.AccountId ?? 0, last?.CharacterId ?? 0, last?.Label ?? [], text),
            LinkTellJsonContext.Default.TellSpokenMessage);

    internal static void Reset()
    {
        Volatile.Write(ref _town, null);
        Volatile.Write(ref _battle, null);
        Volatile.Write(ref _repository, null);
    }

    /// <summary>A message past its bounds is not read further (a counted line of the link, which names no text).</summary>
    private static void Check(int characterId, byte[]? label, byte[]? text)
    {
        if (characterId <= 0 || label is not { Length: <= LabelBytes } || text is not { Length: <= TextBytes })
            throw new InvalidDataException("a tell message is out of its bounds");
    }
}
