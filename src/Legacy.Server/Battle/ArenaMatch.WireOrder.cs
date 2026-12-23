namespace Legacy.Server.Battle;

/// <summary>
/// Under the seats' views (testing.npcViews wide) the order in which a seat's client is sent the events of two locked sections of the match
/// is the order of the match lock.
/// </summary>
public sealed partial class ArenaMatch
{
    internal Action<string, Dictionary<long, List<byte[]>>>? AfterGateHook { get; set; }

    /// <summary>Inside the match lock, at the end of a section: under the views its packets leave now, in the lock's order.</summary>
    private void FlushInGate(Dictionary<long, List<byte[]>> outbound, bool ledger)
    {
        if (!ViewsOn && !LieutenantBuffsOn && !LieutenantArmorOn || Outcome is not null)
            return;
        FlushOrdered(outbound, ledger);
    }

    /// <summary>Right after a path left the match lock.</summary>
    private void AfterGate(string path, Dictionary<long, List<byte[]>> outbound) => AfterGateHook?.Invoke(path, outbound);
}
