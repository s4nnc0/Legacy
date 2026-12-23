using System.Buffers.Binary;
using Legacy.Server.Battle;
using Legacy.Server.Diagnostics;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game;

/// <summary>testing.supportEffects total: the Honor row of the Character panel's 03:12.</summary>
public static class CharacterHonorTotal
{
    /// <summary>Record +4 at byte 12 of the reply: the Honor row's u32, big-endian.</summary>
    public const int HonorOffset = 16;

    /// <summary>The battle modes whose records count: one storage read each at an opening of the panel, no more.</summary>
    public static IReadOnlyList<byte> CountedModes { get; } = [PvpKind.Arena.BattleMode, PvpKind.Melee.BattleMode];

    public static byte[] Fill(GameSessionContext session, byte[] reply, IGameRepository repository)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(reply);
        ArgumentNullException.ThrowIfNull(repository);
        long total = 0;
        try
        {
            if (repository is IArenaRecordRepository records)
                foreach (var mode in CountedModes)
                    total += records.GetArenaRecord(session.AccountId, session.CharacterId, mode)?.Honor ?? 0;
        }
        catch (Exception exception) when (!CharacterInfoRecord.IsFatal(exception))
        {
            ConsoleLog.Warning($"Game[{session.ConnectionId}] Character Info: the Honor was not read ({exception.GetType().Name}: " +
                $"{exception.Message.Split('\n')[0].Trim()}); the row shows 0.");
            return reply;
        }
        ConsoleLog.Info($"Game[{session.ConnectionId}] Character Info: Honor {Shown(total)} of the Arena and Melee records at record +4.");
        BinaryPrimitives.WriteUInt32BigEndian(reply.AsSpan(HonorOffset), (uint)Shown(total));
        return reply;
    }

    /// <summary>The total written: 0..int.MaxValue, as the Gold beside it.</summary>
    public static int Shown(long total) => (int)Math.Clamp(total, 0, int.MaxValue);
}
