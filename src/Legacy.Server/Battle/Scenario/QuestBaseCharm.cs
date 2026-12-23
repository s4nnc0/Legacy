namespace Legacy.Server.Battle.Scenario;

/// <summary>The bound of a base's attribute (world 0x155 + 4 × i, byte 1) in a quest battle's 02:06.</summary>
internal static class QuestBaseCharm
{
    /// <summary>The highest attribute whose charm key stays inside its group.</summary>
    internal const byte MaximumAttribute = 5;

    /// <summary>The owner byte of a place without a base (signed −1).</summary>
    internal const byte NoOwner = 0xFF;

    /// <summary>The attribute the client is sent for an authored one: 0..5 as they are, anything else 0.</summary>
    internal static byte ForClient(byte authored) => authored <= MaximumAttribute ? authored : BattleBaseElements.None;
}
