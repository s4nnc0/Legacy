using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

/// <summary>
/// The breakable scene objects of a PvP battle (LoadData/0002/0300.bin) and what they hold, and the item effects the server keeps.
/// </summary>
public sealed partial class ArenaMatch
{
    /// <summary>Kind 10 is the pot and kind 9 the wooden box.</summary>
    public const int JarKind = 10;
    public const int CrateKind = 9;
    public const int FenceKind = 11;
    public const int FenceHits = 2;

    /// <summary>Kind 11 is an archer platform standing alone in the field.</summary>
    public const int TurretKind = 11;
    public const ushort TurretHealth = 200;
    public const ushort StructureDamage = 20;
    public const byte GearChestKind = 1;
    public const byte WeaponChestKind = 5;
    public const byte LeatherPouchKind = 9;
    public const byte AgedWineKind = 19;

    /// <summary>Item 19 is the Imperial Seal (class 7; LoadData/4001 table 1125 #41/#43): full Musou and 10 s without drain.</summary>
    public const byte ImperialSealKind = AgedWineKind;

    /// <summary>Item 28, the aged wine: a full gauge without the Seal's timer.</summary>
    public const byte WineKind = 28;
    public const byte HuaTuoKind = 29;

    public const int HiddenSeals = 2;

    /// <summary>The Seal's timer: 0x258 ticks.</summary>
    public const uint SealTicks = 600;

    private readonly DateTimeOffset[] _sealUntil = new DateTimeOffset[ArenaBattleCodec.RoleCount];

    /// <summary>A second Seal adds 600 ticks to the running timer, capped at 0xBB8.</summary>
    private DateTimeOffset ExtendedSeal(DateTimeOffset until)
    {
        var now = _clock();
        var extended = (until > now ? until : now) + TimeSpan.FromSeconds(SealTicks / 60.0);
        return extended - now > ItemTimerCap ? now + ItemTimerCap : extended;
    }

    /// <summary>The Seal ticks still to run for a player now.</summary>
    private uint SealCredit(int participant, DateTimeOffset now) => now < _sealUntil[participant]
        ? (uint)Math.Min(0xBB8, (_sealUntil[participant] - now).TotalMilliseconds * 60 / 1000)
        : 0;
    public const byte AxeKind = 21;
    public const byte ArmorKind = 22;
    public const byte BootsKind = 23;
    public const byte MeatKind = 25;
    public const byte FullLifeKind = 26;
    public const int HiddenLeatherPouches = 2;
    public const int JarRoll = 2;
    public const int CrateRoll = 8;

    /// <summary>0x384 ticks of the item timers at 60 ticks a second.</summary>
    public static readonly TimeSpan ItemTimer = TimeSpan.FromSeconds(15);

    /// <summary>The longest item timer.</summary>
    public static readonly TimeSpan ItemTimerCap = TimeSpan.FromSeconds(50);

    /// <summary>A second axe or armor adds to the running timer, as the client does.</summary>
    private DateTimeOffset Extended(DateTimeOffset until)
    {
        var now = _clock();
        var start = until > now ? until : now;
        var extended = start + ItemTimer;
        return extended - now > ItemTimerCap ? now + ItemTimerCap : extended;
    }

    private readonly bool[] _sceneBroken = new bool[BattleSceneObjects.MaximumObjects];
    private readonly byte[] _sceneHits = new byte[BattleSceneObjects.MaximumObjects];
    private readonly ushort[] _sceneDamage = new ushort[BattleSceneObjects.MaximumObjects];
    private int _npcSceneTrace;
    private readonly byte[] _sceneTreasure = new byte[BattleSceneObjects.MaximumObjects];
    private bool _treasuresHidden;
    private readonly DateTimeOffset[] _attackUpUntil = new DateTimeOffset[ArenaBattleCodec.RoleCount];
    private readonly DateTimeOffset[] _defenseUpUntil = new DateTimeOffset[ArenaBattleCodec.RoleCount];
    private readonly int[] _treasures = new int[ArenaBattleCodec.RoleCount];

    public bool IsBroken(int sceneObject) { lock (_gate) return sceneObject is >= 0 and < BattleSceneObjects.MaximumObjects && _sceneBroken[sceneObject]; }

    public int TreasuresOf(int participant) { lock (_gate) return _treasures[participant]; }

    public byte TreasureIn(int sceneObject) { lock (_gate) { HideTreasures(); return _sceneTreasure[sceneObject]; } }

    public static bool IsBreakable(int kind) => kind is JarKind or CrateKind or FenceKind;

    /// <summary>The Life an item kind restores, 0 for the others.</summary>
    public static ushort LifeOfItem(byte kind) => kind switch
    {
        CampaignBattleRuntime.BunKind => CampaignBattleRuntime.BunLife,
        HealingKind => HealingLife,
        MeatKind => 200,
        FullLifeKind => 400,
        _ => 0,
    };

    /// <summary>A hit's damage with the attacker's axe and the target's armor (x2 attack, x2 defense for 15 s).</summary>
    private ushort Scaled(int attacker, int target, int damage)
    {
        var now = _clock();
        if (target >= 0 && target == _npcHitFor) damage = MarkedNpcHit(target);
        if (attacker >= 0 && now < _attackUpUntil[attacker]) damage *= 2;
        if (target >= 0 && now < _defenseUpUntil[target]) damage /= 2;
        return (ushort)Math.Clamp(damage, 1, ushort.MaxValue);
    }

    /// <summary>The server's side of a picked-up item: its Musou, its timers, its treasure count.</summary>
    private void ApplyItem(int participant, byte kind, Dictionary<long, List<byte[]>> outbound)
    {
        switch (kind)
        {
            case AgedWineKind when _seats[participant] is { Musou: { } gauge } seat:
                // The Imperial Seal: the gauge full, and for 600 ticks the client does not drain it.
                _sealUntil[participant] = ExtendedSeal(_sealUntil[participant]);
                if (gauge.Active)
                    gauge.DrainCredit = SealTicks;
                while (gauge.GainForAcceptedHit(0)) { }
                Queue(outbound, seat.Participant, ArenaBattleCodec.Musou(new ArenaBattleCodec.Events(), 0, gauge.Value));
                break;
            case WineKind or HuaTuoKind when _seats[participant] is { Musou: { } gauge } seat:
                if (kind == HuaTuoKind)
                {
                    _health[participant] = _maximum[participant];
                    foreach (var other in PopulatedSeats(-1))
                        Queue(outbound, other.Participant, ArenaBattleCodec.Health(new ArenaBattleCodec.Events(),
                            ArenaBattleCodec.RoleOf(other.Participant, participant), _health[participant]));
                }
                while (gauge.GainForAcceptedHit(0)) { }
                Queue(outbound, seat.Participant, ArenaBattleCodec.Musou(new ArenaBattleCodec.Events(), 0, gauge.Value));
                break;
            case AxeKind:
                _attackUpUntil[participant] = Extended(_attackUpUntil[participant]);
                break;
            case ArmorKind:
                _defenseUpUntil[participant] = Extended(_defenseUpUntil[participant]);
                break;
            case BootsKind:
                _speedUpUntil[participant] = Extended(_speedUpUntil[participant]);
                break;
            case <= 14:
                _treasures[participant]++;
                ConsoleLog.Info($"Arena match {Id}: p{participant} picked up treasure kind {kind}; treasures {_treasures[participant]}.");
                break;
        }
    }

    /// <summary>
    /// What a seat that populates after the battle began has missed: event 46 for every object already broken and event 41 for every item
    /// still lying.
    /// </summary>
    private List<byte[]> LateSceneState(int sequence)
    {
        var packets = new List<byte[]>();
        var broken = new ArenaBattleCodec.Events();
        for (var index = 0; index < BattleSceneObjects.MaximumObjects; index++)
            if (_sceneBroken[index])
                ArenaBattleCodec.DestroySceneObject(broken, (byte)index, ArenaBattleCodec.NoAttacker);
        for (var index = 0; index < BattleSceneObjects.MaximumObjects; index++)
            if (_sceneDamage[index] > 0 && !_sceneBroken[index])
                ArenaBattleCodec.SceneHealth(broken, (byte)index,
                    (ushort)Math.Max(0, (_sceneHealth[index] == 0 ? TurretHealth : _sceneHealth[index]) - _sceneDamage[index]));
        if (CapturesBoundaries) LateBoundaries(broken);
        if (broken.Count > 0)
            packets.Add(broken.Build(sequence));
        for (var slot = 0; slot < ItemSlots; slot++)
            if (_itemKind[slot] != 0)
                packets.Add(CampaignBattleCodec.BuildItemSpawn(sequence, (byte)slot, _itemKind[slot],
                    (ushort)Math.Clamp(_itemX[slot] / 5, 0, 7999), (ushort)Math.Clamp(_itemZ[slot] / 5, 0, 7999), _itemLasting[slot]));
        return packets;
    }

    private void HideTreasures()
    {
        if (_treasuresHidden) return;
        _treasuresHidden = true;
        var crates = Rules.SceneObjects.Where(item => item.Kind == CrateKind).Select(item => item.Index).ToList();
        if (HideTestTreasures(crates))
            return;
        for (var pouch = 0; pouch < HiddenLeatherPouches && crates.Count > 0; pouch++)
        {
            var pick = Roll(crates.Count);
            _sceneTreasure[crates[pick]] = LeatherPouchKind;
            crates.RemoveAt(pick);
        }
        for (var seal = 0; seal < HiddenSeals && crates.Count > 0; seal++)
        {
            var pick = Roll(crates.Count);
            _sceneTreasure[crates[pick]] = ImperialSealKind;
            crates.RemoveAt(pick);
        }
    }

    /// <summary>Client event 19 of a player's own actor: the object breaks on every client and drops its content.</summary>
    private void SceneHit(int participant, ClientSceneHitEvent hit, Dictionary<long, List<byte[]>> outbound)
    {
        if (RoleIn(participant, hit.Role) is var actor && actor != 0)
        {
            if (_npcSceneTrace++ < 30)
                ConsoleLog.Info($"Arena match {Id}: NPC role {actor} of p{participant} hit scene object {hit.SceneObject} " +
                    $"(kind {Rules.SceneObjects.FirstOrDefault(item => item.Index == hit.SceneObject)?.Kind.ToString() ?? "base structure"}); ignored.");
            return;
        }
        if (_down[participant] || Find(participant) is not { } player)
            return;
        var target = Rules.SceneObjects.FirstOrDefault(item => item.Index == hit.SceneObject);
        if (target is null && _structures.TryGetValue((byte)hit.SceneObject, out var structure))
        {
            StructureHit(participant, player, structure, outbound);
            return;
        }
        if (CapturesBoundaries && target is not null && BoundaryHit(participant, player, target, outbound)) return;
        if (target is not null && WallHit(participant, player, target, outbound)) return;
        if (MapObjectsBreak && target is not null && MapObjectHit(participant, player, target, outbound)) return;
        if (target is null || !IsBreakable(target.Kind) || _sceneBroken[target.Index])
        {
            if (SceneHitTraced())
                Trace($"scene hit from p{participant} on object {hit.SceneObject} (kind {target?.Kind.ToString() ?? "none"}) ignored");
            return;
        }
        if (target.Kind == TurretKind)
        {
            var damage = (ushort)Math.Min(TurretHealth, StructureHitDamage(participant));
            _sceneHealth[target.Index] = TurretHealth;
            AimAtObject(participant, target.Index, outbound);
            _sceneDamage[target.Index] = (ushort)Math.Min(TurretHealth, _sceneDamage[target.Index] + damage);
            var left = (ushort)(TurretHealth - _sceneDamage[target.Index]);
            foreach (var seat in PopulatedSeats(-1))
                Queue(outbound, seat.Participant, ArenaBattleCodec.SceneHealth(new ArenaBattleCodec.Events(), target.Index, left));
            if (_sceneHits[target.Index]++ < 3 || left == 0)
                ConsoleLog.Info($"Arena match {Id}: p{participant} hit the archer platform {target.Index} (kind 11): {left}/{TurretHealth}.");
            if (left > 0)
                return;
        }
        HideTreasures();
        _sceneBroken[target.Index] = true;
        foreach (var seat in PopulatedSeats(-1))
            Queue(outbound, seat.Participant, ArenaBattleCodec.DestroySceneObject(new ArenaBattleCodec.Events(), target.Index,
                player.Spawn.ObjectId));
        var treasure = _sceneTreasure[target.Index];
        var kinds = new List<byte>();
        if (treasure != 0)
            kinds.Add(treasure);
        else if (target.Kind == JarKind && Roll(JarRoll) == 0)
            kinds.Add(CampaignBattleRuntime.BunKind);
        else if (target.Kind == CrateKind)
            kinds.AddRange(CrateContents());
        for (var index = 0; index < kinds.Count; index++)
            SpawnItem(kinds[index], target.ActionX + index * 40, target.ActionZ, _clock(), outbound, lasting: treasure is >= GearChestKind and <= 14);
        ConsoleLog.Info($"Arena match {Id}: p{participant} ({player.Name}) broke scene object {target.Index} (kind {target.Kind}) " +
            $"at {target.ActionX}/{target.ActionZ}: {(kinds.Count == 0 ? "nothing" : $"item kind(s) {string.Join("+", kinds)}")}" +
            $"{(treasure != 0 ? " (hidden)" : "")}.");
    }
}
