using Legacy.Server.Configuration;

namespace Legacy.Server.Game;

/// <summary><see cref="FriendSharingTestingRule"/>: the switch of the Friend List's Sharing and View.</summary>
public static class FriendSharing
{
    private static volatile FriendSharingTestingRule _rule = FriendSharingTestingRule.Off;

    /// <summary>The rule afterwards (testing.friendSharing, set once at start in both roles).</summary>
    public static FriendSharingTestingRule Rule => _rule;

    public static bool On => _rule != FriendSharingTestingRule.Off;

    /// <summary>Sets the rule; a value outside the enum is refused and the rule stays.</summary>
    public static void Use(FriendSharingTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.friendSharing must be off or retail; the configuration gives {rule:D}.");
        _rule = rule;
    }

    /// <summary>The start line of testing.friendSharing.</summary>
    public static string StartLine() => _rule == FriendSharingTestingRule.Off
        ? "Friend sharing: Off (under friends retail 040A is refused, 040D answers -1106 #273 and every row of 040C reads Closed)."
        : "Friend sharing: Retail (040A opens or closes the own friend list for one friend, 040C shows Open or Closed per friend, 040D shows " +
          "the list of a friend who opened it to the asker, -1106 #273 otherwise and -118 for one that is no friend).";

    /// <summary>The warning of a configuration without the friend list; null when there is one.</summary>
    public static string? Warning() => On && !Friends.On
        ? "Friend sharing: Retail has no effect: testing.friends is off, so there is no friend list."
        : null;
}
