using System.Buffers.Binary;
using System.Runtime.CompilerServices;

namespace Legacy.Server.Game.Scenario;

/// <summary>
/// testing.progression retail: the House introduction 5730184 starts only after the client's command 195 of this House entry has been
/// answered and has ended.
/// </summary>
internal static class HouseIntroAfterTask195
{
    private sealed class Visit
    {
        public bool Answered;
        public bool Ended;
    }

    private static readonly ConditionalWeakTable<GameSessionContext, Visit> Visits = new();

    /// <summary>Command 195's 14 08 of this House entry was answered with result 1 (<see cref="HouseOwnerCommand.TryAnswer"/>).</summary>
    internal static void Answered(GameSessionContext session)
    {
        var visit = Visits.GetValue(session, _ => new Visit());
        visit.Answered = true;
        visit.Ended = false;
    }

    /// <summary>
    /// Every C2S the House introduction sees, before it decides: a new connection (0001), a scene sync (030A), a scene load (680B request)
    /// or the room state (0301) begin a new entry.
    /// </summary>
    internal static void Observe(GameSessionContext session, ReadOnlySpan<byte> request)
    {
        if (request.Length < 2) return;
        switch ((GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(request))
        {
            case GameOpcode.Login or GameOpcode.GameSync or GameOpcode.SceneLoad or GameOpcode.RoomState:
                Visits.Remove(session);
                break;
            case GameOpcode.SceneControlReady when request.Length == 2:
                if (Visits.TryGetValue(session, out var visit) && visit.Answered)
                    visit.Ended = true;
                break;
        }
    }

    /// <summary>Whether 7602 5730184 may go now: command 195 of this entry was answered and its destroy's 6819 has come.</summary>
    internal static bool MayStart(GameSessionContext session) => Visits.TryGetValue(session, out var visit) && visit.Ended;
}
