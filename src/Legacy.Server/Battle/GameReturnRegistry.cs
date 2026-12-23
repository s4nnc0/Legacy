using System.Net;
using System.Security.Cryptography;
using Legacy.Server.Domain;

namespace Legacy.Server.Battle;

public enum GameReturnDestination : byte
{
    Results = 1,
    House = 2
}

public sealed record GameReturnAdmission(
    int AccountId,
    int CharacterId,
    GameReturnDestination Destination,
    long Generation,
    long SourceConnectionId,
    TutorialAttemptResult? Result = null);

public sealed class GameReturnRegistry
{
    private enum ResultTransferPhase
    {
        ResultsArmed,
        ResultsConsumed,
        HouseArmed,
        HouseConsumed,
        Expired
    }

    private sealed record ResultTransfer(TutorialAttemptResult Result, ResultTransferPhase Phase);

    private sealed record Lease(
        GameReturnAdmission Admission,
        byte[] Token,
        IPAddress ExpectedAddress,
        DateTimeOffset ExpiresAt);

    private readonly object _gate = new();
    private readonly Dictionary<int, Lease> _leases = [];
    private readonly Dictionary<int, ResultTransfer> _results = [];
    private readonly Dictionary<int, (int AccountId, long SourceConnectionId, long Generation)>
        _claimedBattles = [];
    private readonly Func<DateTimeOffset> _clock;
    private long _houseGeneration;

    public GameReturnRegistry(Func<DateTimeOffset>? clock = null)
        => _clock = clock ?? (() => DateTimeOffset.UtcNow);

    internal int RetainedResultCount { get { lock (_gate) return _results.Count; } }
    internal int RetainedProvenanceCount { get { lock (_gate) return _claimedBattles.Count; } }

    public bool TryArmResults(
        BattleAdmission battle,
        ReadOnlySpan<byte> token,
        IPAddress expectedAddress,
        TimeSpan lifetime)
        => TryArmResultsCore(battle, token, expectedAddress, lifetime, null);

    public bool TryArmResults(
        BattleAdmission battle,
        ReadOnlySpan<byte> token,
        IPAddress expectedAddress,
        TimeSpan lifetime,
        TutorialAttemptResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return TryArmResultsCore(battle, token, expectedAddress, lifetime, result);
    }

    private bool TryArmResultsCore(
        BattleAdmission battle,
        ReadOnlySpan<byte> token,
        IPAddress expectedAddress,
        TimeSpan lifetime,
        TutorialAttemptResult? result)
    {
        ArgumentNullException.ThrowIfNull(battle);
        if (result is not null &&
            (result.AccountId != battle.AccountId || result.CharacterId != battle.CharacterId ||
             result.BattleGeneration != battle.Generation || result.SourceConnectionId != battle.SourceConnectionId))
        {
            return false;
        }
        ReleaseSupersededLease(battle);
        return TryArm(
            new GameReturnAdmission(
                battle.AccountId,
                battle.CharacterId,
                GameReturnDestination.Results,
                battle.Generation,
                battle.SourceConnectionId,
                result),
            token,
            expectedAddress,
            lifetime);
    }

    public bool TryArmHouse(
        int accountId,
        int characterId,
        ReadOnlySpan<byte> token,
        IPAddress expectedAddress,
        long sourceConnectionId,
        TimeSpan lifetime,
        out long generation)
        => TryArmHouseCore(accountId, characterId, token, expectedAddress,
            sourceConnectionId, lifetime, null, out generation);

    public bool TryArmHouse(
        int accountId,
        int characterId,
        ReadOnlySpan<byte> token,
        IPAddress expectedAddress,
        long sourceConnectionId,
        TimeSpan lifetime,
        TutorialAttemptResult result,
        out long generation)
    {
        ArgumentNullException.ThrowIfNull(result);
        return TryArmHouseCore(accountId, characterId, token, expectedAddress,
            sourceConnectionId, lifetime, result, out generation);
    }

    private bool TryArmHouseCore(
        int accountId,
        int characterId,
        ReadOnlySpan<byte> token,
        IPAddress expectedAddress,
        long sourceConnectionId,
        TimeSpan lifetime,
        TutorialAttemptResult? result,
        out long generation)
    {
        generation = Interlocked.Increment(ref _houseGeneration);
        return TryArm(
            new GameReturnAdmission(
                accountId,
                characterId,
                GameReturnDestination.House,
                generation,
                sourceConnectionId,
                result),
            token,
            expectedAddress,
            lifetime);
    }

    public bool Holds(int characterId, ReadOnlySpan<byte> token, IPAddress remoteAddress)
    {
        ArgumentNullException.ThrowIfNull(remoteAddress);
        if (characterId <= 0 || token.Length != Login.LoginTicketRegistry.TokenLength)
            return false;
        lock (_gate)
            return _leases.TryGetValue(characterId, out var lease) && lease.ExpiresAt > _clock() &&
                lease.ExpectedAddress.Equals(remoteAddress.MapToIPv6()) &&
                CryptographicOperations.FixedTimeEquals(token, lease.Token);
    }

    public bool TryConsume(
        int characterId,
        ReadOnlySpan<byte> token,
        IPAddress remoteAddress,
        out GameReturnAdmission admission)
    {
        admission = default!;
        ArgumentNullException.ThrowIfNull(remoteAddress);
        if (characterId <= 0 || token.Length != Login.LoginTicketRegistry.TokenLength)
            return false;
        lock (_gate)
        {
            if (!_leases.TryGetValue(characterId, out var lease))
                return false;
            if (lease.ExpiresAt <= _clock())
            {
                _leases.Remove(characterId);
                SetResultPhase(lease.Admission.Result, ResultTransferPhase.Expired);
                return false;
            }
            if (!lease.ExpectedAddress.Equals(remoteAddress.MapToIPv6()) ||
                !CryptographicOperations.FixedTimeEquals(token, lease.Token))
            {
                return false;
            }
            _leases.Remove(characterId);
            SetResultPhase(lease.Admission.Result, lease.Admission.Destination == GameReturnDestination.Results
                ? ResultTransferPhase.ResultsConsumed : ResultTransferPhase.HouseConsumed);
            admission = lease.Admission;
            return true;
        }
    }

    private bool TryArm(
        GameReturnAdmission admission,
        ReadOnlySpan<byte> token,
        IPAddress expectedAddress,
        TimeSpan lifetime)
    {
        ArgumentNullException.ThrowIfNull(admission);
        ArgumentNullException.ThrowIfNull(expectedAddress);
        if (admission.AccountId <= 0 || admission.CharacterId <= 0 ||
            admission.Generation <= 0 || admission.SourceConnectionId <= 0 ||
            token.Length != Login.LoginTicketRegistry.TokenLength ||
            lifetime <= TimeSpan.Zero)
        {
            return false;
        }
        if (admission.Result is { } result &&
            (result.AccountId != admission.AccountId || result.CharacterId != admission.CharacterId))
        {
            return false;
        }
        var lease = new Lease(
            admission,
            token.ToArray(),
            expectedAddress.MapToIPv6(),
            _clock().Add(lifetime));
        lock (_gate)
        {
            if (_leases.TryGetValue(admission.CharacterId, out var existing) &&
                existing.ExpiresAt > _clock())
            {
                return false;
            }
            var battleKey = (admission.AccountId,
                admission.SourceConnectionId, admission.Generation);
            if (admission.Destination == GameReturnDestination.Results)
            {
                if ((_claimedBattles.TryGetValue(admission.CharacterId, out var prior) &&
                     (prior.AccountId != admission.AccountId ||
                      admission.SourceConnectionId < prior.SourceConnectionId ||
                      (admission.SourceConnectionId == prior.SourceConnectionId &&
                       admission.Generation <= prior.Generation))) ||
                    (admission.Result is { } candidate &&
                     _results.TryGetValue(admission.CharacterId, out var last) &&
                     last.Result.AttemptId == candidate.AttemptId))
                {
                    return false;
                }
            }
            else if (admission.Result is { } returning &&
                     (!_results.TryGetValue(admission.CharacterId, out var transfer) ||
                      transfer.Phase != ResultTransferPhase.ResultsConsumed || transfer.Result != returning))
            {
                return false;
            }
            if (existing is not null)
                SetResultPhase(existing.Admission.Result, ResultTransferPhase.Expired);
            _leases[admission.CharacterId] = lease;
            if (admission.Destination == GameReturnDestination.Results)
            {
                _claimedBattles[admission.CharacterId] = battleKey;
                if (admission.Result is { } initial)
                    _results[admission.CharacterId] = new ResultTransfer(initial, ResultTransferPhase.ResultsArmed);
                else
                    _results.Remove(admission.CharacterId);
            }
            else
            {
                SetResultPhase(admission.Result, ResultTransferPhase.HouseArmed);
            }
            return true;
        }
    }

    /// <summary>
    /// <see cref="ReturnLeasePolicy"/>: before a Results lease is armed, a live lease it may replace is removed, so it does not refuse the
    /// new one.
    /// </summary>
    private void ReleaseSupersededLease(BattleAdmission battle)
    {
        lock (_gate)
        {
            if (_leases.TryGetValue(battle.CharacterId, out var live) && live.ExpiresAt > _clock() &&
                ReturnLeasePolicy.MayReplace(live.Admission, battle))
                _leases.Remove(battle.CharacterId);
        }
    }

    // Caller holds _gate.
    private void SetResultPhase(TutorialAttemptResult? result, ResultTransferPhase phase)
    {
        if (result is not null && _results.TryGetValue(result.CharacterId, out var transfer) &&
            transfer.Result == result)
            _results[result.CharacterId] = transfer with { Phase = phase };
    }
}
