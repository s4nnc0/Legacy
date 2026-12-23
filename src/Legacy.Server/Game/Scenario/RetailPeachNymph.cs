using Legacy.Server.Domain;
using Legacy.Server.Persistence;
using Legacy.Server.Protocol;

namespace Legacy.Server.Game.Scenario;

/// <summary>The Peach Nymph's Teleport (task 401) toward the Peach Garden under testing.progression retail: below the Status Lt.</summary>
public static class RetailPeachNymph
{
    /// <summary>The Status Lt.</summary>
    public const byte LieutenantColonel = 5;

    /// <summary>The reason byte of a row below Lt.</summary>
    public const byte RankReason = 2;

    /// <summary>Whether the character is below Lt.</summary>
    public static bool Below(IGameRepository repository, GameSessionContext session)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(session);
        CharacterProgress? progress;
        try
        {
            progress = CharacterProgressStore.Of(repository)?.GetProgress(session.AccountId, session.CharacterId);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            progress = null;
        }
        return (progress?.Status ?? 0) < LieutenantColonel;
    }

    public static byte[] BuildRefused(int sequence, byte destination)
    {
        var writer = new NetworkPacketWriter();
        GameWireCodec.WriteOpcode(writer, GameOpcode.SceneTaskData);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        writer.WriteUInt16(CityPeachNymph.Teleport);
        writer.WriteByte(1);
        writer.WriteByte(destination);
        writer.WriteByte(RankReason);
        writer.WriteByte(0);
        writer.WriteUInt32(0);
        writer.WriteBytes(new byte[30 * 5]);
        return writer.ToArray();
    }
}
