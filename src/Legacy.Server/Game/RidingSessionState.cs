using Legacy.Server.World;

namespace Legacy.Server.Game;

/// <summary>Transient mount state and client sequence watermarks for one connection.</summary>
public sealed class RidingSessionState
{
    private int? _lastCommandSequence;
    private int? _lastMovementSequence;

    public bool Mounted { get; set; }
    public SceneSpawn? Position { get; set; }

    // Requests use the client's shared incrementing 32-bit sequence.
    public bool TryAcceptCommand(int sequence) => Accept(ref _lastCommandSequence, sequence);
    public bool TryAcceptMovement(int sequence) => Accept(ref _lastMovementSequence, sequence);

    private static bool Accept(ref int? previous, int sequence)
    {
        if (previous.HasValue && unchecked(sequence - previous.Value) <= 0)
            return false;
        previous = sequence;
        return true;
    }

    public void ClearBody()
    {
        Mounted = false;
        Position = null;
    }

    public void Reset()
    {
        ClearBody();
        _lastCommandSequence = null;
        _lastMovementSequence = null;
    }
}
