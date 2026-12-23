namespace Legacy.Server.Battle;

public sealed partial class ArenaNpcField
{
    /// <summary>
    /// The lieutenants the match has now: bit p for lieutenant p, whose record 120 + p no NPC member takes (S2C 32 builds it).
    /// </summary>
    internal int LieutenantRecordsNow() => LieutenantRecords();
}
