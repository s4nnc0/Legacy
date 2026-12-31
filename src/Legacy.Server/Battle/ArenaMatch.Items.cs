using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Battle;

/// <summary>Items of a PvP battle.</summary>
public sealed partial class ArenaMatch
{
    public const int ItemSlots = CampaignBattleRuntime.ItemSlots;
    public static readonly TimeSpan ItemLifetime = CampaignBattleRuntime.ItemLifetime;

    private readonly byte[] _itemKind = new byte[ItemSlots];
    private readonly int[] _itemX = new int[ItemSlots];
    private readonly int[] _itemZ = new int[ItemSlots];
    private readonly DateTimeOffset[] _itemAt = new DateTimeOffset[ItemSlots];
    private readonly bool[] _itemLasting = new bool[ItemSlots];
    private int _nextItem;
    private int _practiceSealSlot = -1;
    private DateTimeOffset _practiceSealDue;

    private void PracticeSealTick(DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        if (Rules.Map != 13 || Rules.Mode != ArenaBattleCodec.ArenaMode ||
            _practiceSealSlot >= 0 || now < _practiceSealDue) return;
        var empty = Array.IndexOf(_itemKind, (byte)0);
        if (empty < 0) return;
        _nextItem = _practiceSealSlot = empty;
        SpawnItem(ImperialSealKind, 18748, 18312, now, outbound, lasting: true);
    }
    private readonly (int X, int Z)[] _npcPlaces = new (int X, int Z)[NpcIds.Capacity];
    private readonly bool[] _npcPlaced = new bool[NpcIds.Capacity];
    private readonly int[] _flasks = new int[ArenaBattleCodec.RoleCount];
    private readonly int[] _flaskColour = new int[ArenaBattleCodec.RoleCount];
    private readonly int[] _attackLevel = new int[ArenaBattleCodec.RoleCount];
    private readonly int[] _upgrades = new int[ArenaBattleCodec.RoleCount];

    /// <summary>The flasks a player spent on upgrades.</summary>
    private readonly int[] _flasksUsed = new int[ArenaBattleCodec.RoleCount];

    /// <summary>Kind 24: restores 100 Life.</summary>
    public const byte HealingKind = 24;
    public const ushort HealingLife = 100;

    /// <summary>Hook: a roll from 0 to the bound, exclusive.</summary>
    internal Func<int, int> Roll { get; set; } = bound => Random.Shared.Next(bound);

    public int FlasksOf(int participant) { lock (_gate) return _flasks[participant]; }

    public int UpgradesOf(int participant) { lock (_gate) return _upgrades[participant]; }

    public byte ItemIn(int slot) { lock (_gate) return slot is >= 0 and < ItemSlots ? _itemKind[slot] : (byte)0; }

    /// <summary>Named officers per side that carry a weapon or gear chest.</summary>
    public const int ChestOfficersPerTeam = 2;

    private static ChestOfficersTestingRule _chestOfficersRule = ChestOfficersTestingRule.Table;

    /// <summary>The rule the match was created with: under None no officer carries a chest and no roll is drawn for one.</summary>
    private readonly ChestOfficersTestingRule _chestOfficersMode = _chestOfficersRule;

    /// <summary>The named officers of each side that carry a chest (testing.chestOfficers, set once at start).</summary>
    public static ChestOfficersTestingRule ChestOfficersRule => _chestOfficersRule;

    /// <summary>The rule of every match started afterwards; a value outside the enum is refused and the rule stays.</summary>
    public static void UseChestOfficersRule(ChestOfficersTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.chestOfficers must be table or none; the configuration gives {rule:D}.");
        _chestOfficersRule = rule;
    }

    /// <summary>The start line of testing.chestOfficers.</summary>
    public static string ChestOfficersStartLine(ChestOfficersTestingRule rule) =>
        $"Chest officers: {rule} (" + (rule == ChestOfficersTestingRule.None
            ? "no officer carries a weapon or gear chest and no roll is drawn for one"
            : $"{ChestOfficersPerTeam} named officers of each side carry a weapon or gear chest, drawn at the first fall") + ").";

    private readonly Dictionary<ushort, byte> _chestOfficers = [];
    private bool _chestOfficersChosen;

    public byte ChestOf(ushort officerObject) { lock (_gate) { ChooseChestOfficers(); return _chestOfficers.GetValueOrDefault(officerObject); } }

    private void ChooseChestOfficers()
    {
        if (_chestOfficersChosen) return;
        _chestOfficersChosen = true;
        if (_chestOfficersMode == ChestOfficersTestingRule.None)
            return;
        foreach (var team in new byte[] { 0, 1 })
        {
            var officers = Rules.Sources.Where(source => ChestCandidate(source) && source.Team == team)
                .Select(source => source.ObjectId).ToList();
            for (var chest = 0; chest < ChestOfficersPerTeam && officers.Count > 0; chest++)
            {
                var pick = Roll(officers.Count);
                var chosen = officers[pick];
                _chestOfficers[chosen] = Roll(2) == 0 ? WeaponChestKind : GearChestKind;
                officers.RemoveAt(pick);
                // A supply base drops one chest at most (its second officer's fall), so its other officer leaves the draw.
                if (Rules.Sources.FirstOrDefault(source => source.ObjectId == chosen) is { Role: CampaignUnitRole.SupplyOfficer } supply)
                    officers.RemoveAll(objectId => Rules.Sources.Any(source => source.ObjectId == objectId &&
                        source.Role == CampaignUnitRole.SupplyOfficer && source.Base == supply.Base));
            }
        }
    }

    private void ObserveNpc(ushort role, ushort x, ushort z)
    {
        _npcPlaces[role] = (x, z);
        _npcPlaced[role] = true;
        if (PlayerMapShared) NoteMapNpc(role, x, z);
    }

    /// <summary>
    /// The drop of an NPC a player felled, at the place the attacker's client last reported for it: the kind (0 none), the buns, and
    /// whether it waits for the corpse.
    /// </summary>
    private (byte Kind, int Buns, bool Held) Drop(ArenaNpcField.NpcFall fallen, ushort role, DateTimeOffset now, Dictionary<long, List<byte[]>> outbound)
    {
        var kind = (byte)0;
        var buns = 0;
        if (PracticeMap && fallen.Leader && fallen.Source is { Prototype: 104, Team: 2 })
        {
            var point = _npcPlaced[role] ? _npcPlaces[role] : (fallen.Source.X * 50, fallen.Source.Z * 50);
            _npcPlaced[role] = false;
            SpawnItem(ImperialSealKind, point.Item1, point.Item2, now, outbound);
            return (ImperialSealKind, 0, false);
        }
        if (RareBunCaptain(fallen)) kind = RareBunDrop(); else
        switch (fallen.Source.Role)
        {
            // Soldiers inside a base never drop a flask; only the captain in the centre of a field formation drops (a flask, a meat bun or
            // nothing).
            case CampaignUnitRole.Soldier when fallen.Leader && fallen.Source.Base < 0:
                var roll = Roll(CampaignBattleRuntime.CaptainRoll);
                kind = roll < CampaignBattleRuntime.CaptainFlasks ? CampaignBattleRuntime.FlaskKind :
                    roll < CampaignBattleRuntime.CaptainFlasks + CampaignBattleRuntime.CaptainBuns ? CampaignBattleRuntime.BunKind : (byte)0;
                break;
            case CampaignUnitRole.Field when fallen.Leader:
                ChooseChestOfficers();
                if (_chestOfficers.GetValueOrDefault(fallen.Source.ObjectId) is not 0 and var chest)
                    kind = chest;
                else
                    buns = 2;
                break;
            case CampaignUnitRole.SupplyOfficer when fallen.SecondSupplyOfficer && SupplyDropsHealing:
                kind = HealingKind;
                break;
            case CampaignUnitRole.SupplyOfficer when fallen.SecondSupplyOfficer:
                // The first supply officer drops nothing, the second two meat buns or a weapon / gear chest (the chest when one of the
                // base's supply officers was drawn to carry it).
                ChooseChestOfficers();
                var supplyChest = Rules.Sources.Where(source => source.Role == CampaignUnitRole.SupplyOfficer &&
                        source.Base == fallen.Source.Base)
                    .Select(source => _chestOfficers.GetValueOrDefault(source.ObjectId)).FirstOrDefault(chest => chest != 0);
                if (supplyChest != 0)
                    kind = supplyChest;
                else
                    buns = 2;
                break;
        }
        if (DoubleBunFor(kind, buns)) (kind, buns) = (HealingKind, 0);
        var (x, z) = _npcPlaced[role] ? _npcPlaces[role] : (fallen.Source.X * 50, fallen.Source.Z * 50);
        if (HoldDrop(role, kind, buns, kind <= 14, (x, z), now))
            return (kind, buns, true);
        _npcPlaced[role] = false;
        if (kind != 0)
            SpawnItem(kind, x, z, now, outbound, lasting: kind <= 14);
        for (var bun = 0; bun < buns; bun++)
            SpawnItem(CampaignBattleRuntime.BunKind, x + (bun == 0 ? -40 : 40), z, now, outbound);
        return (kind, buns, false);
    }

    private void SpawnItem(byte kind, int x, int z, DateTimeOffset now, Dictionary<long, List<byte[]>> outbound,
        bool lasting = false)
    {
        var slot = (byte)_nextItem;
        for (var probe = 0; probe < ItemSlots && _itemLasting[slot] && _itemKind[slot] != 0; probe++)
            slot = (byte)((slot + 1) % ItemSlots);
        if (slot == _practiceSealSlot && _itemKind[slot] != 0) return;
        _nextItem = (slot + 1) % ItemSlots;
        _itemKind[slot] = kind;
        _itemLasting[slot] = lasting;
        _itemAt[slot] = now;
        _itemX[slot] = x;
        _itemZ[slot] = z;
        var wireX = (ushort)Math.Clamp(x / 5, 0, 7999);
        var wireZ = (ushort)Math.Clamp(z / 5, 0, 7999);
        foreach (var seat in PopulatedSeats(-1))
            Queue(outbound, seat.Participant, [CampaignBattleCodec.BuildItemSpawn(seat.Sequence, slot, kind, wireX, wireZ, lasting)]);
    }

    /// <summary>Client event 18 of a player's own actor: confirmed to every client when the slot holds an item near it.</summary>
    private void Pickup(int participant, ClientItemPickupEvent pickup, Dictionary<long, List<byte[]>> outbound)
    {
        var slot = pickup.Slot;
        if (RoleIn(participant, pickup.Role) != 0 || slot >= ItemSlots || _itemKind[slot] == 0 || _down[participant] ||
            Math.Abs(pickup.X - _itemX[slot]) > CampaignBattleRuntime.PickupReach ||
            Math.Abs(pickup.Z - _itemZ[slot]) > CampaignBattleRuntime.PickupReach)
            return;
        var kind = _itemKind[slot];
        if (slot == _practiceSealSlot)
        {
            _practiceSealSlot = -1;
            _practiceSealDue = _clock().AddSeconds(2.5);
        }
        _itemKind[slot] = 0;
        if (SpawnedRoleEvents) BroadcastPickup(slot, participant, outbound); else
        foreach (var seat in PopulatedSeats(-1))
            Queue(outbound, seat.Participant, [CampaignBattleCodec.BuildItemPickup(seat.Sequence, slot,
                ArenaBattleCodec.RoleOf(seat.Participant, participant))]);
        if (kind == CampaignBattleRuntime.FlaskKind)
        {
            _flasks[participant] = Math.Min(CampaignFlaskRing.MaximumFlasks, _flasks[participant] + 1);
            _flaskColour[participant] = slot % 3;
            if (SpawnedRoleEvents) SeeBoundPickup(participant, slot % 3); else
            foreach (var seat in PopulatedSeats(-1))
                SeePickup(seat.Participant, participant, slot % 3);
        }
        else if (LifeOfItem(kind) is > 0 and var life)
        {
            _health[participant] = (ushort)Math.Min(_maximum[participant], _health[participant] + life);
            foreach (var seat in PopulatedSeats(-1))
                Queue(outbound, seat.Participant, ArenaBattleCodec.Health(new ArenaBattleCodec.Events(),
                    ArenaBattleCodec.RoleOf(seat.Participant, participant), _health[participant]));
        }
        else
            ApplyItem(participant, kind, outbound);
        Resonate(participant, kind, outbound);
        Trace($"p{participant} picked up item {slot} (kind {kind}); flasks {_flasks[participant]}, Life {_health[participant]}");
    }

    /// <summary>Client event 1 (the Flask Upgrade key): the ring's type to every client, the ring emptied.</summary>
    private void FlaskUpgrade(int participant, Dictionary<long, List<byte[]>> outbound)
    {
        if (_flasks[participant] == 0 || _down[participant] || Find(participant) is not { } player)
            return;
        SeedUpgradeLevels(participant);
        var flasks = _flasks[participant];
        var comboBefore = _attackLevel[participant];
        var type = RingTypeAtCount(participant, player);
        if (LuckRandom && !LuckPress(participant, player, ref type, outbound)) return;
        if (!AcceptUpgrade(participant, type) || !AcceptTemper(participant, type))
            return;
        ApplyTemper(participant, type);
        if (type == 7)
            _attackLevel[participant] = Math.Min(3, _attackLevel[participant] + 1);
        _flasksUsed[participant] += _flasks[participant];
        ApplyFlaskTimer(participant, type, _flasks[participant]);
        _flasks[participant] = 0;
        if (CountsAsUpgrade(type))
            _upgrades[participant]++;
        SendFlaskUpgrade(participant, player, type, outbound);
        if (LieutenantBuffsOn || LieutenantArmorOn) BuffsAfterUpgrade(participant, type, outbound);
        ConsoleLog.Info($"Arena match {Id}: p{participant} used a flask upgrade at {flasks} flask(s): type {type}" +
            $"{(CountsAsUpgrade(type) ? "" : " (a random timed upgrade, not counted)")}, combo level {comboBefore} -> " +
            $"{_attackLevel[participant]}, special item {player.Loadout?.SpecialItemId ?? 0}, upgrades {_upgrades[participant]}.");
    }

    /// <summary>The upgrades Results count: every type but the random timed ones (2, 3, 4).</summary>
    internal static bool CountsAsUpgrade(byte type) => type is not (2 or 3 or 4);

    private void ExpireItems(DateTimeOffset now)
    {
        for (var slot = 0; slot < ItemSlots; slot++)
            if (_itemKind[slot] != 0 && !_itemLasting[slot] && now - _itemAt[slot] > ItemLifetime)
                _itemKind[slot] = 0;
    }
}
