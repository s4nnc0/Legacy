namespace Legacy.Server.Game;

/// <summary>Maps a character's chosen force to the town scenes that force owns.</summary>
public static class ForceCity
{
    /// <summary>Scene-id prefix for a force, or null when the force uses the bare zone names.</summary>
    public static string? PrefixFor(byte force) => force switch
    {
        1 or 5 or 13 => "wei-",
        3 or 9 => "shu-",
        _ => null
    };

    /// <summary>Zones that exist once per force.</summary>
    private static readonly HashSet<string> PerForceZones = new(StringComparer.Ordinal)
    {
        "west-plaza", "central-plaza", "east-plaza",
        "west-tavern", "central-tavern", "east-tavern",
        "market", "courtyard", "office", "guild-room"
    };

    /// <summary>The scene id a force should reach for the requested zone.</summary>
    public static string Resolve(string sceneId, byte force)
    {
        ArgumentNullException.ThrowIfNull(sceneId);
        if (!PerForceZones.Contains(sceneId))
            return sceneId;
        var prefix = PrefixFor(force);
        return prefix is null ? sceneId : prefix + sceneId;
    }
}
