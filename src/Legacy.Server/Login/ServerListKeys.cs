using Legacy.Server.Configuration;

namespace Legacy.Server.Login;

public static class ServerListKeys
{
    /// <summary>The Game endpoint records of the 02:03 reply.</summary>
    public const int EndpointCount = 5;

    /// <summary>The key 02:01 looks for: the server id byte of every 02:07 record.</summary>
    public const byte ServerIdKey = 1;

    private static ServerListKeysTestingRule _rule = ServerListKeysTestingRule.Index;

    public static ServerListKeysTestingRule Rule => _rule;

    /// <summary>The first test of the hook: false under index.</summary>
    public static bool ByForce => _rule == ServerListKeysTestingRule.Forces;

    public static void Use(ServerListKeysTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.serverListKeys must be index or forces; the configuration gives {rule:D}.");
        _rule = rule;
    }

    /// <summary>The five keys under forces for <paramref name="scenarioId"/>.</summary>
    public static byte[] For(byte scenarioId)
    {
        var forces = LoginWireCodec.ScenarioForces(scenarioId);
        var keys = new List<byte>(EndpointCount + forces.Length) { ServerIdKey };
        foreach (var force in forces)
            if (force != 0 && !keys.Contains(force))
                keys.Add(force);
        if (keys.Count > EndpointCount)
            throw new InvalidDataException(
                $"testing.serverListKeys forces: scenario {scenarioId} needs {keys.Count} Game endpoint keys " +
                $"({string.Join(", ", keys)}), the 02:03 reply carries {EndpointCount}; use index or a scenario with at most " +
                $"{EndpointCount - 1} forces.");
        for (var key = (byte)(ServerIdKey + 1); keys.Count < EndpointCount; key++)
            if (!keys.Contains(key))
                keys.Add(key);
        return [.. keys];
    }

    public static void Check(ServerListKeysTestingRule rule, byte scenarioId)
    {
        if (rule == ServerListKeysTestingRule.Forces)
            _ = For(scenarioId);
    }

    /// <summary>The start line's text.</summary>
    public static string StartLine() =>
        $"02:03 Game endpoint keys: {_rule} (" + (ByForce
            ? $"byte 8 of the five endpoints is {ServerIdKey}, the scenario's forces, then the smallest unused numbers: scenario 9 " +
              $"{string.Join(", ", For(9))}, scenario 3 {string.Join(", ", For(3))}; after 02:09 the client finds the force " +
              "picked on World Selection, after 02:01 the server id 1"
            : "byte 8 of the five endpoints is 1, 2, 3, 4, 5; after 02:09 a force that is not among them, Wei 13 under scenario 9, " +
              "gets text 0x133 and the title") + ").";
}
