using System.Text.Json.Serialization;

namespace Legacy.Server.Configuration;

/// <summary>Who decides the owner of a PvP battle's NPC groups.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<NpcBrokerMode>))]
public enum NpcBrokerMode
{
    Live,

    /// <summary>The old distance rule decides; the broker only counts what it would do.</summary>
    Shadow,

    /// <summary>The old distance rule, with no broker work.</summary>
    Legacy,
}

/// <summary>NPC authority in PvP battles.</summary>
public sealed record NpcAuthorityOptions
{
    public NpcBrokerMode Broker { get; init; } = NpcBrokerMode.Live;

    /// <summary>How often each seat's link line is written (seconds).</summary>
    public int SeatLogSeconds { get; init; } = 10;

    public NpcLedgerMode Ledger { get; init; } = NpcLedgerMode.Off;

    public FlushPullMode FlushPull { get; init; } = FlushPullMode.Off;

    public int FlushPullMs { get; init; } = 100;

    public PathArrivalMode PathArrival { get; init; } = PathArrivalMode.Off;

    public RelayEncodingMode Relay { get; init; } = RelayEncodingMode.PerBit;

    public const int FlushPullMsMinimum = 34;
    public const int FlushPullMsMaximum = 500;

    public void ValidateLag()
    {
        if (!Enum.IsDefined(Ledger) || !Enum.IsDefined(FlushPull) || !Enum.IsDefined(PathArrival) || !Enum.IsDefined(Relay) ||
            FlushPullMs is < FlushPullMsMinimum or > FlushPullMsMaximum)
            throw new InvalidDataException($"npcAuthority.ledger must be off or on, flushPull off or watched, flushPullMs " +
                $"{FlushPullMsMinimum}..{FlushPullMsMaximum}, pathArrival off or proven, relay perBit or chunked.");
    }

    public string LagLine() =>
        $"NPC lag ledger: {Ledger} (log only); flush pull: {FlushPull}" +
        (FlushPull == FlushPullMode.Watched ? $" (S2C 73 at most every {FlushPullMs} ms to a silent owner near another player; its client answers C2S 37)" : "") +
        $"; path arrival: {PathArrival}" + (PathArrival == PathArrivalMode.Proven ? " (a Wait lieutenant's S2C 55 goal 300 world farther)" : "") +
        $"; relay encoding: {Relay}.";
}
