using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    /// <summary>The revive delay lines a match writes at most (queued, written after the match lock).</summary>
    public const int ReviveInstantLines = 100;

    /// <summary>Instant's wait after the fall: one clock tick, so a slow of the fall's own report is from before the return.</summary>
    public static readonly TimeSpan InstantReviveWait = TimeSpan.FromTicks(1);

    private int _reviveInstantLines;

    /// <summary>This match brings a fallen place back in the first tick after the fall.</summary>
    private bool ReviveRuleAdded => _reviveDelayMode == ReviveDelayTestingRule.Instant;

    /// <summary>The fall's key after the fall: instant one clock tick, else the rule's wait.</summary>
    private TimeSpan FallWait => _reviveDelayMode switch
    {
        ReviveDelayTestingRule.Instant => InstantReviveWait,
        _ => ReviveWait,
    };

    /// <summary>The start line of instant.</summary>
    public static string ReviveInstantStartLine() => $"Revive delay: Instant (a fallen player or fill-in comes back in the first tick after the fall, without waiting for its corpse; the place, the Life, the {ReviveProtection.TotalSeconds:0} s protection and events 28, 19 and 32 unchanged).";

    /// <summary>
    /// A return under instant: one line (at most <see cref="ReviveInstantLines"/> a match), written after the match lock.
    /// </summary>
    private void Revived(int place, DateTimeOffset now)
    {
        if (_reviveInstantLines < ReviveInstantLines)
        {
            _reviveInstantLines++;
            var fall = _reviveAt[place] - FallWait;
            var who = _fillIns is { } state && state.IsSeat[place] ? $"fill-in p{place}" : $"p{place}";
            AuthorityLine($"revive delay {_reviveDelayMode}: {who} back {(now - fall).TotalMilliseconds:0} ms after the fall (the first tick after the fall).");
        }
    }

    /// <summary>The withdraw timing's report line under instant: the fall is the fall's key less <see cref="FallWait"/>.</summary>
    private string CorpseWithdrawLine(int place, int reporter, ushort role, DateTimeOffset now) =>
        $"withdraw timing: p{place}'s corpse is gone on p{reporter}'s client (C2S 17, role {role}) " +
        $"{(now - (_reviveAt[place] - FallWait)).TotalMilliseconds:0} ms after the fall; {CorpseEvents(place)}, " +
        "the return in the next tick.";

    /// <summary>
    /// What the corpse report sends, for its line: under playerMap shared the owner of a fill-in gets events 15 and 9 instead of 19.
    /// </summary>
    private string CorpseEvents(int place) => PlayerMapShared && IsFillInUnit(place)
        ? $"events 15 and 9 to its owner p{_fillIns!.Driver[place]}, event 19 to the other clients now"
        : "event 19 to the other clients now";
}
