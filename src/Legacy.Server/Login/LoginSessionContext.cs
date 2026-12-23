namespace Legacy.Server.Login;

public sealed class LoginSessionContext
{
    public LoginSessionContext(long connectionId) => ConnectionId = connectionId;

    public long ConnectionId { get; }
    public int AccountId { get; set; }
    public bool EulaAccepted { get; set; }
    public Action? RetireConnection { get; set; }
    public HashSet<int> AdvertisedSlotIds { get; } = [];

    /// <summary>
    /// The version of the connection's last 02:04 of 19 bytes (0: none yet), kept under testing.clientBuild updated
    /// (<see cref="ClientBuildCheck"/>).
    /// </summary>
    public int ClientBuild { get; set; }
}
