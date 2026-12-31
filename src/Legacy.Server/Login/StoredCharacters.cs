using System.Collections.Concurrent;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Game;

namespace Legacy.Server.Login;

/// <summary>
/// The stored characters whose name or look the client has no room or no table row for, which every packet therefore carries with a safe
/// value (<see cref="CharacterNames.Wire"/>, <see cref="SafeLook.Of"/>).
/// </summary>
internal static class StoredCharacters
{
    /// <summary>The characters noted at most; past it a character gets its safe values and no line.</summary>
    public const int Noted = 4096;

    /// <summary>The noted characters with their whole names.</summary>
    private static readonly ConcurrentDictionary<int, string> Names = new();

    /// <summary>One warning for a character whose name is cut or whose look is replaced, once a start.</summary>
    public static void Note(Character character)
    {
        ArgumentNullException.ThrowIfNull(character);
        if (!CharacterNames.On && !SafeLook.Active)
            return;
        var cut = CharacterNames.Wire(character.Name).Length != character.Name.Length;
        var faults = SafeLook.Faults(character);
        if (!cut && faults.Length == 0 || Names.ContainsKey(character.Id) || Names.Count >= Noted || !Names.TryAdd(character.Id, character.Name))
            return;
        ConsoleLog.Warning($"Character {character.Id} of account {character.AccountId} is stored with " +
            string.Join(" and ", new[]
            {
                cut ? $"a name of {character.Name.Length} letters (sent as its first {CharacterNames.Letters})" : "",
                faults.Length == 0 ? "" : $"{faults} outside the client's tables (sent with a safe value)",
            }.Where(part => part.Length > 0)) + "; the stored row stays as it is.");
    }

    /// <summary>The whole stored name of a character a 02:07 lists as <paramref name="shown"/>.</summary>
    public static string WholeName(int characterId, string shown) =>
        CharacterNames.On && Names.TryGetValue(characterId, out var name) && CharacterNames.Wire(name) == shown ? name : shown;

    /// <summary>Hook: a new start.</summary>
    internal static void Forget() => Names.Clear();
}
