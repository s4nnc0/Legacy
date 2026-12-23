namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    private readonly bool[] _placeReported = new bool[ArenaBattleCodec.RoleCount];

    /// <summary>The places of the players in the battle, standing, whose client reported a place (called under the match lock).</summary>
    private List<(int X, int Z)> RespawnHolders() =>
        Participants.Where(item => !_gone[item.Index] && !_down[item.Index] && _placeReported[item.Index])
            .Select(item => _positions[item.Index]).ToList();
}
