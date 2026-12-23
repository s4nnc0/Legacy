namespace Legacy.Server.Battle.Scenario;

/// <summary>The items lying on a PvE battle's field under <see cref="Configuration.ProgressionTestingRule.Retail"/>.</summary>
internal sealed class BattleItemField
{
    internal const int Slots = 64;

    /// <summary>How far a pickup may be reported from its item, in action units (the client reports only an item it touches).</summary>
    internal const int PickupReach = 500;

    /// <summary>The flasks the client's ring holds at most.</summary>
    internal const int MaximumFlasks = 7;

    /// <summary>The chests a participant takes a quest battle.</summary>
    internal const int ChestsPerParticipant = 2;

    /// <summary>The server keeps a flask or a meat bun this long (the client removes it after 0xE10 ticks, 60 s).</summary>
    internal static TimeSpan ServerLifetime => TimeSpan.FromSeconds(120);

    private readonly byte[] _kind = new byte[Slots];
    private readonly bool[] _lasting = new bool[Slots];
    private readonly TimeSpan[] _at = new TimeSpan[Slots];
    private readonly int[] _x = new int[Slots];
    private readonly int[] _z = new int[Slots];
    private int _next;

    /// <summary>The flasks the player's ring holds now (0..7) and the colour of the last one (slot % 3).</summary>
    internal int Flasks { get; private set; }
    internal int FlaskColour { get; private set; }

    internal int FlasksCollected { get; private set; }
    internal int BunsEaten { get; private set; }
    internal int WeaponChests { get; private set; }
    internal int GearChests { get; private set; }
    internal int ItemsDropped { get; private set; }

    /// <summary>Drops that found no free slot.</summary>
    internal int NoSlot { get; private set; }

    /// <summary>Chests taken beyond <see cref="ChestsPerParticipant"/> (no event 42).</summary>
    internal int ChestsRefused { get; private set; }

    internal int Chests => WeaponChests + GearChests;

    /// <summary>The kind in a slot, 0 when it is free.</summary>
    internal byte KindIn(int slot) => slot is >= 0 and < Slots ? _kind[slot] : (byte)0;

    internal bool LastingIn(int slot) => slot is >= 0 and < Slots && _lasting[slot];

    /// <summary>The slots that hold an item now.</summary>
    internal int Held
    {
        get
        {
            var held = 0;
            foreach (var kind in _kind)
                if (kind != 0)
                    held++;
            return held;
        }
    }

    internal bool TrySpawn(byte kind, int x, int z, TimeSpan now, int sequence, List<byte[]> packets)
    {
        if (!RetailItemDrops.IsDropKind(kind))
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "A PvE fall drops only the kinds 1, 5, 18 and 20.");
        Expire(now);
        var slot = FreeSlot(_kind, _next);
        if (slot < 0)
        {
            NoSlot++;
            return false;
        }
        _next = (slot + 1) % Slots;
        var lasting = RetailItemDrops.IsChest(kind);
        _kind[slot] = kind;
        _lasting[slot] = lasting;
        _at[slot] = now;
        _x[slot] = x;
        _z[slot] = z;
        ItemsDropped++;
        packets.Add(CampaignBattleCodec.BuildItemSpawn(sequence, (byte)slot, kind, (ushort)Math.Clamp(x / 5, 0, 7999),
            (ushort)Math.Clamp(z / 5, 0, 7999), lasting));
        return true;
    }

    internal static int FreeSlot(ReadOnlySpan<byte> kinds, int next)
    {
        for (var probe = 0; probe < kinds.Length; probe++)
        {
            var candidate = (next + probe) % kinds.Length;
            if (kinds[candidate] == 0)
                return candidate;
        }
        return -1;
    }

    /// <summary>Frees the slot of every flask or meat bun older than <see cref="ServerLifetime"/>; a chest stays.</summary>
    internal void Expire(TimeSpan now)
    {
        for (var slot = 0; slot < Slots; slot++)
            if (_kind[slot] != 0 && !_lasting[slot] && now - _at[slot] > ServerLifetime)
                _kind[slot] = 0;
    }

    /// <summary>
    /// Client event 18 of <paramref name="role"/> (<paramref name="bound"/>: the caller's test that it is the bound participant's own
    /// role).
    /// </summary>
    internal byte TryPickup(byte role, bool bound, byte slot, ushort x, ushort z, int sequence, List<byte[]> packets)
    {
        if (!bound || role >= 128 || slot >= Slots || _kind[slot] == 0 ||
            Math.Abs(x - _x[slot]) > PickupReach || Math.Abs(z - _z[slot]) > PickupReach)
            return 0;
        var kind = _kind[slot];
        _kind[slot] = 0;
        _lasting[slot] = false;
        // A box (kinds 1..8) under the cap; 546's leather pouch (kind 9) is no box and never refused by it.
        if (RetailItemDrops.IsChest(kind) && (!Legacy.Server.Configuration.ProgressionRules.Retail || IsBox(kind)) && Chests >= ChestsPerParticipant)
        {
            ChestsRefused++;
            return 0;
        }
        packets.Add(CampaignBattleCodec.BuildItemPickup(sequence, slot, role));
        switch (kind)
        {
            case RetailItemDrops.FlaskKind:
                Flasks = Math.Min(MaximumFlasks, Flasks + 1);
                FlaskColour = slot % 3;
                FlasksCollected++;
                break;
            case RetailItemDrops.BunKind:
                BunsEaten++;
                break;
            case RetailItemDrops.WeaponChestKind:
                WeaponChests++;
                break;
            case RetailItemDrops.GearChestKind:
                GearChests++;
                break;
            case >= 9 and <= 14:
                // 546's leather pouch (QuestMissionRuntime.Obtaining.cs).
                Pouches++;
                break;
            case 24:
                MeatbunsEaten++;
                break;
            case 19:
                SealsTaken++;
                break;
        }
        return kind;
    }

    /// <summary>
    /// A box of the client's classes 4 and 5 (kinds 1..8: the gear box, the weapon box): the ones <see cref="ChestsPerParticipant"/> caps.
    /// </summary>
    internal static bool IsBox(byte kind) => kind is >= 1 and <= 8;

    /// <summary>
    /// The kinds a crate of quest 546 holds (QuestMissionRuntime.Obtaining.cs): 24 the meat bun of 100 Life, 19 the Imperial Seal, 9 the
    /// leather pouch.
    /// </summary>
    internal static bool IsCrateKind(byte kind) => kind is 24 or 19 or 9;

    /// <summary>546's pouches, meat buns of kind 24 and Imperial Seals taken.</summary>
    internal int Pouches { get; private set; }
    internal int MeatbunsEaten { get; private set; }
    internal int SealsTaken { get; private set; }

    internal bool TrySpawnCrate(byte kind, int x, int z, TimeSpan now, int sequence, List<byte[]> packets)
    {
        if (!IsCrateKind(kind))
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "A crate of 546 holds only the kinds 24, 19 and 9.");
        Expire(now);
        var slot = FreeSlot(_kind, _next);
        if (slot < 0)
        {
            NoSlot++;
            return false;
        }
        _next = (slot + 1) % Slots;
        var lasting = RetailItemDrops.IsChest(kind);
        _kind[slot] = kind;
        _lasting[slot] = lasting;
        _at[slot] = now;
        _x[slot] = x;
        _z[slot] = z;
        ItemsDropped++;
        packets.Add(CampaignBattleCodec.BuildItemSpawn(sequence, (byte)slot, kind, (ushort)Math.Clamp(x / 5, 0, 7999),
            (ushort)Math.Clamp(z / 5, 0, 7999), lasting));
        return true;
    }

    /// <summary>The ring emptied by an applied flask upgrade.</summary>
    internal void EmptyRing() => Flasks = 0;

    /// <summary>
    /// The ring at the battle's start as the client's bootstrap leaves it: the special item's flasks with the colour of a new battle, 0.
    /// </summary>
    internal void StartRing(int flasks)
    {
        Flasks = Math.Clamp(flasks, 0, MaximumFlasks);
        FlaskColour = 0;
    }
}
