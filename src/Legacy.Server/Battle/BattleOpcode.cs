namespace Legacy.Server.Battle;

public enum BattleOpcode : ushort
{
    ConnectionProbe = 0x0001,
    ResourceBatch = 0x0203,
    ResourceCommit = 0x0204,
    Bootstrap = 0x0206,
    StageInitializationComplete = 0x0207,
    StageInitialization = 0x0208,
    ResourceCommitResult = 0x027D,
    PostAuthenticationReady = 0x0501,
    WorldEventActivation = 0x6401,
    TutorialOutcome = 0x6402,
    BattleResultPrimary = 0x6403,
    BattleResultSecondary = 0x6404,
    LoadingRow = 0x6405,
    StagePresentation = 0x6406,
    ResourceActivation = 0x6407,
    ClientProtocolReport = 0x7F01
}
