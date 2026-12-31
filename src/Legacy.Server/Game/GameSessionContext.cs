using Legacy.Server.World;
using System.Net;

namespace Legacy.Server.Game;

public sealed class GameSessionContext
{
    public GameSessionContext(long connectionId, IPAddress? remoteAddress = null)
    {
        ConnectionId = connectionId;
        RemoteAddress = remoteAddress ?? IPAddress.Loopback;
    }

    public long ConnectionId { get; }

    /// <summary>Whether a click menu is on screen.</summary>
    public bool ClickMenuOpen { get; set; }

    public IPAddress RemoteAddress { get; }
    public int AccountId { get; set; }
    public int CharacterId { get; set; }
    internal (int Character, string Plaza)? TavernReturn { get; set; }
    public int CurrentSceneKey { get; set; }
    public int PendingSceneKey { get; set; }
    public SceneSpawn? PendingSpawn { get; set; }
    public SceneSpawn Spawn { get; set; } = new(0, 0, 0, 0);
    public SceneSpawn LastPosition { get; set; } = new(0, 0, 0, 0);
    public bool Mounted { get => Riding.Mounted; set => Riding.Mounted = value; }
    internal byte VisitCamp { get; set; }
    internal bool RemountOnSync { get; set; }
    internal bool MountForbidden { get; set; }
    public RidingSessionState Riding { get; } = new();
    public LieutenantHouse Lieutenants { get; } = new();
    public HashSet<int> StartedClientScripts { get; } = [];
    public int? OutstandingClientScript { get; set; }
    public byte[] LoginToken { get; set; } = [];
    public FirstBattleSessionState FirstBattle { get; } = new();
    public FirstBattleResultsState FirstBattleResults { get; } = new();
    public WardrobeSessionState Wardrobe { get; } = new();
    public ArmorySessionState Armory { get; } = new();
    public FurnitureStorageSessionState FurnitureStorage { get; } = new();
    public GardenShedSessionState GardenShed { get; } = new();

    /// <summary>Animal handle whose removal is waiting for a farewell scene to finish.</summary>
    public int PendingFarewellRemoval { get; set; }

    /// <summary>
    /// Whether the connection's last 03:0A entered a scene the tells kept for its character are given in (<see cref="BattleTell"/>): any
    /// but Results.
    /// </summary>
    public bool HeldTellsReady { get; set; }

    /// <summary>
    /// The character whose Communication Settings this connection has asked the storage for (<see cref="CommunicationSettings"/>).
    /// </summary>
    public int CommunicationCharacterId { get; set; }
}
