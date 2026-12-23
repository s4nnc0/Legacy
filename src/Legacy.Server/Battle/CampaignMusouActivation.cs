using System.Buffers.Binary;

namespace Legacy.Server.Battle;

internal static class CampaignMusouActivation
{
    internal static bool TryApprove(CampaignBattleRuntime? runtime, BattleMusouGauge? gauge,
        int sequence, List<byte[]> responses)
    {
        if (runtime is null || runtime.Outcome is not null || runtime.HealthOf(0) == 0 ||
            gauge is null || gauge.Active || gauge.Maximum == 0 || gauge.Value != gauge.Maximum)
            return false;
        var packet = new byte[9];
        packet[0] = 0x65;
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(1), sequence);
        // Seven-bit event 64 followed by a seven-bit zero terminator, no body.
        packet[7] = 64;
        responses.Add(packet);
        return true;
    }
}
