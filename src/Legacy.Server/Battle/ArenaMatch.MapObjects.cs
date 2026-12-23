using Legacy.Server.Configuration;

namespace Legacy.Server.Battle;

public sealed partial class ArenaMatch
{
    private static MapObjectsTestingRule _mapObjectsRule = MapObjectsTestingRule.Ignore;

    /// <summary>The rule of every match created afterwards (set once at start); a value outside the enum is refused.</summary>
    public static void UseMapObjectsRule(MapObjectsTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.mapObjects must be ignore or retail; the configuration gives {rule:D}.");
        _mapObjectsRule = rule;
    }

    public static MapObjectsTestingRule MapObjectsRule => _mapObjectsRule;

    /// <summary>Scene kind 20, "Gunpowder Case".</summary>
    public const int GunpowderCaseKind = 20;

    public const ushort GunpowderCaseHealth = 70;

    /// <summary>How long a fire burns after event 46.</summary>
    public static readonly TimeSpan MapFireDuration = TimeSpan.FromSeconds(10);

    /// <summary>The shortest time from a population answer to that seat's event 22.</summary>
    public static readonly TimeSpan LateMapFireDelay = TimeSpan.FromSeconds(5);

    private const int MapObjectLines = 40;

    /// <summary>The fires of one match, a bit a group.</summary>
    private sealed class MapFires
    {
        public int Burning;
        public int Over;
        public readonly DateTimeOffset[] OutAt = new DateTimeOffset[ArenaBattleCodec.MapFireGroups];
        public readonly int[] Owed = new int[ArenaBattleCodec.RoleCount];
        public readonly DateTimeOffset[] From = new DateTimeOffset[ArenaBattleCodec.RoleCount];
        public int Lines;
    }

    private readonly MapFires? _mapFires = _mapObjectsRule == MapObjectsTestingRule.Retail ? new MapFires() : null;

    private bool MapObjectsBreak => _mapFires is not null;

    /// <summary>The start line of <paramref name="rule"/>.</summary>
    public static string MapObjectsStartLine(MapObjectsTestingRule rule) => $"Map objects: {rule} (" + (rule == MapObjectsTestingRule.Retail
        ? $"scene kind {GunpowderCaseKind} 'Gunpowder Case', {GunpowderCaseHealth} Life, both teams; event 3 per hit, event 46 at 0 with the " +
          $"client's fire attack line; no drop, no rebuild; the clients light the case's fire group about 1 s later and event 22 command " +
          $"{ArenaBattleCodec.MapFireCommand} puts it out {MapFireDuration.TotalSeconds:0} s after event 46; the fire takes no Life; hits on the kinds " +
          "17 'Bridge Layer' and 18 'xBridge Layer' are ignored, the bridges stay raised"
        : $"hits on the Gunpowder Cases, kind {GunpowderCaseKind}, and on the bridges, kinds 17 and 18, are ignored") + ").";

    /// <summary>A player's hit on a 0300.bin object: true when it was a Gunpowder Case (handled here).</summary>
    private bool MapObjectHit(int participant, ArenaParticipant player, BattleSceneObject target, Dictionary<long, List<byte[]>> outbound)
    {
        if (_mapFires is not { } fires || target.Kind != GunpowderCaseKind)
            return false;
        var index = target.Index;
        if (_sceneBroken[index])
            return true;
        var damage = StructureHitDamage(participant);
        var first = _sceneDamage[index] == 0;
        _sceneHealth[index] = GunpowderCaseHealth;
        AimAtObject(participant, index, outbound);
        _sceneDamage[index] = (ushort)Math.Min(GunpowderCaseHealth, _sceneDamage[index] + damage);
        var left = (ushort)(GunpowderCaseHealth - _sceneDamage[index]);
        foreach (var seat in PopulatedSeats(-1))
            Queue(outbound, seat.Participant, ArenaBattleCodec.SceneHealth(new ArenaBattleCodec.Events(), index, left));
        if (left > 0)
        {
            if (first && fires.Lines++ < MapObjectLines)
                AuthorityLine($"p{participant} ({player.Name}) hit Gunpowder Case {index}: {left}/{GunpowderCaseHealth}.");
            return true;
        }
        _sceneBroken[index] = true;
        foreach (var seat in PopulatedSeats(-1))
            Queue(outbound, seat.Participant, ArenaBattleCodec.DestroySceneObject(new ArenaBattleCodec.Events(), index, player.Spawn.ObjectId));
        LightMapFire(fires, target.FireGroup, _clock());
        if (fires.Lines++ < MapObjectLines)
            AuthorityLine($"p{participant} ({player.Name}) broke Gunpowder Case {index} (kind {GunpowderCaseKind}) at {target.ActionX}/{target.ActionZ}: " +
                (target.FireGroup < ArenaBattleCodec.MapFireGroups
                    ? $"fire group {target.FireGroup} burns for {MapFireDuration.TotalSeconds:0} s."
                    : $"fire group {target.FireGroup} is not one the client keeps, no event 22 for it."));
        return true;
    }

    /// <summary>Event 46 went out: every seat in the battle lights the group; another case of a burning group extends it.</summary>
    private void LightMapFire(MapFires fires, int group, DateTimeOffset now)
    {
        if (group >= ArenaBattleCodec.MapFireGroups)
            return;
        var bit = 1 << group;
        fires.OutAt[group] = now + MapFireDuration;
        fires.Burning |= bit;
        fires.Over &= ~bit;
        foreach (var seat in PopulatedSeats(-1))
            fires.Owed[seat.Participant] |= bit;
    }

    /// <summary>A population answer replayed event 46 for every broken case: its client lights all their groups from now.</summary>
    private void OweMapFires(int participant, DateTimeOffset now)
    {
        if (_mapFires is not { } fires)
            return;
        fires.Owed[participant] = fires.Burning | fires.Over;
        fires.From[participant] = now + LateMapFireDelay;
    }

    /// <summary>The clock: each seat whose client burns a group whose time is over gets one event 22 for it, one packet a seat.</summary>
    private void MapFiresTick(DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        if (_mapFires is not { } fires || (fires.Burning | fires.Over) == 0)
            return;
        for (var group = 0; group < ArenaBattleCodec.MapFireGroups; group++)
        {
            var bit = 1 << group;
            if ((fires.Burning & bit) == 0 || now < fires.OutAt[group])
                continue;
            fires.Burning &= ~bit;
            fires.Over |= bit;
            if (fires.Lines++ < MapObjectLines)
                AuthorityLine($"fire group {group} goes out (event 22 command {ArenaBattleCodec.MapFireCommand}).");
        }
        foreach (var seat in PopulatedSeats(-1))
        {
            if (HoldsPushes && !ReferenceEquals(_armedSeat[seat.Participant], seat)) fires.From[seat.Participant] = now + LateMapFireDelay;
            var due = fires.Owed[seat.Participant] & fires.Over;
            if (due == 0 || now < fires.From[seat.Participant])
                continue;
            var events = new ArenaBattleCodec.Events();
            for (var group = 0; group < ArenaBattleCodec.MapFireGroups; group++)
                if ((due & 1 << group) != 0)
                    ArenaBattleCodec.ExtinguishMapFire(events, group);
            fires.Owed[seat.Participant] &= ~due;
            Queue(outbound, seat.Participant, events);
        }
    }
}
