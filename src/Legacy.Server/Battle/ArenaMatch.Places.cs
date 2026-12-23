namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    private void ForgetPlaces(IEnumerable<ushort> roles)
    {
        foreach (var role in roles)
        {
            if (role >= _npcPlaced.Length)
                continue;
            _npcPlaced[role] = false;
            _npcPlaces[role] = default;
            _stuckSince[role] = default;
        }
    }
}
