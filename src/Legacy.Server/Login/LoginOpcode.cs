namespace Legacy.Server.Login;

public enum LoginOpcode : ushort
{
    ConnectionProbe = 0x0001,
    AccountLogin = 0x0101,
    CharacterSelection = 0x0201,
    ServerList = 0x0203,
    LoginNotice = 0x0204,
    LauncherFileCheck = 0x0205,
    LauncherVersionCheck = 0x0206,
    CharacterData = 0x0207,
    AlternateCharacterSelection = 0x0209,
    CharacterListContinuation = 0x020C,
    CharacterCreation = 0x0301,
    CharacterDeletion = 0x0302,
    CharacterNameCheck = 0x0304,
    ClockSync = 0x0401
}
