using Legacy.Server.Configuration;
using Legacy.Server.Protocol;

namespace Legacy.Server.Battle;

public static class BattleAiSeeds
{
    public const uint State = 12345;

    public const uint Multiplier = 1462184103;

    public const uint Increment = 97931;

    /// <summary>The payload of 05:01 under seeded: the sequence, result 0, state, mult, inc and the record count 0.</summary>
    public const int ReadyPayload = 24;

    /// <summary>The payload of 02:7D under seeded: the sequence, result 0, state, mult and inc.</summary>
    public const int CommitPayload = 20;

    private static AiSeedTestingRule _rule = AiSeedTestingRule.Zero;

    /// <summary>The rule the process runs with (the runtime check of both roles reads it).</summary>
    public static AiSeedTestingRule Rule => _rule;

    /// <summary>Whether 05:01 and 02:7D carry the seeds.</summary>
    public static bool On => _rule == AiSeedTestingRule.Seeded;

    /// <summary>Refuses, as the start does, a value outside the enum; the rule then stays.</summary>
    public static void Use(AiSeedTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new ArgumentOutOfRangeException(nameof(rule), rule, "testing.aiSeed must be zero or seeded.");
        _rule = rule;
    }

    /// <summary>S2C 05:01 with the seeds: the opcode, then <see cref="ReadyPayload"/> bytes.</summary>
    public static byte[] PostAuthenticationReady(int sequence)
    {
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16((ushort)BattleOpcode.PostAuthenticationReady);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        writer.WriteUInt32(State);
        writer.WriteUInt32(Multiplier);
        writer.WriteUInt32(Increment);
        writer.WriteInt32(0);
        return writer.ToArray();
    }

    /// <summary>S2C 02:7D with the seeds: the opcode, then <see cref="CommitPayload"/> bytes.</summary>
    public static byte[] ResourceCommitResult(int sequence)
    {
        var writer = new NetworkPacketWriter();
        writer.WriteUInt16((ushort)BattleOpcode.ResourceCommitResult);
        writer.WriteInt32(sequence);
        writer.WriteInt32(0);
        writer.WriteUInt32(State);
        writer.WriteUInt32(Multiplier);
        writer.WriteUInt32(Increment);
        return writer.ToArray();
    }

    /// <summary>The rule's start line.</summary>
    public static string StartLine(AiSeedTestingRule rule) => $"AI seeds: {rule} (" + (rule == AiSeedTestingRule.Seeded
        ? $"05:01 carries state {State}, mult {Multiplier}, inc {Increment} and 0 records in {ReadyPayload} bytes, 02:7D the same " +
          $"three in {CommitPayload} bytes; the client's AI rolls take their own chances"
        : "05:01 and 02:7D carry 8 bytes; the client's AI seeds stay 0 and every roll with a chance above 0 passes") + ").";

    /// <summary>The seeds as the trace line of a battle names them.</summary>
    internal static string Describe() => On
        ? $"seeded (state {State}, mult {Multiplier}, inc {Increment})"
        : "zero (every AI roll with a chance above 0 passes)";
}
