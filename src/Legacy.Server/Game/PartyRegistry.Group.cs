namespace Legacy.Server.Game;

internal static partial class PartyRegistry
{
    /// <summary>The characters of a character's party, itself among them; none when it is in no party.</summary>
    public static int[] MembersOf(int characterId)
    {
        lock (Gate)
        {
            EnteredProbe?.Invoke();
            return ByCharacter.TryGetValue(characterId, out var own) ? [.. own.Group.Members.Select(member => member.CharacterId)] : [];
        }
    }
}
