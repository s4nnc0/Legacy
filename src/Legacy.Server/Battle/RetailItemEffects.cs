namespace Legacy.Server.Battle;

/// <summary>
/// The effects of the special and support items in the PvE battles under <see cref="Configuration.ProgressionTestingRule.Retail"/> (the
/// First Battle 573, the quest battles, a Campaign battle), the functions every runtime shares.
/// </summary>
internal static class RetailItemEffects
{
    public const ushort BuddhistScriptures = BattleSupportItems.BuddhistScriptures, ConfucianClassics = BattleSupportItems.ConfucianClassics;
    public const ushort HuaTuosJournal = BattleSupportItems.HuaTuosJournal, AgedWine = 47, Remedy = 48;

    /// <summary>The highest prototype type whose group leader carries a name tag.</summary>
    public const int NamedPrototypeTypeLimit = 7;

    /// <summary>The Remedy's Musou a second (the Arena's <see cref="ArenaMatch.PassiveMusouPerSecond"/>).</summary>
    public const int RemedyPerSecond = ArenaMatch.PassiveMusouPerSecond;

    /// <summary>The Remedy's step: <see cref="RemedyPerSecond"/> once a second.</summary>
    public static readonly TimeSpan RemedyInterval = TimeSpan.FromSeconds(1);

    /// <summary>The configuration's wire 36 and its bit 0x20, "Equipped Items Off".</summary>
    public const int EquippedItemsWire = 36;
    public const byte EquippedItemsOffBit = 0x20;

    /// <summary>The highest Honor the Results row's byte shows.</summary>
    public const byte ResultsHonorMaximum = byte.MaxValue;

    public static uint Honor(uint baseHonor, ReadOnlySpan<ushort> slots)
    {
        var buddhist = false;
        var confucian = false;
        foreach (var slot in slots)
        {
            buddhist |= slot == BuddhistScriptures;
            confucian |= slot == ConfucianClassics;
        }
        return buddhist ? (uint)((ulong)baseHonor * 15 / 10)
            : confucian ? (uint)Math.Min(uint.MaxValue, (ulong)baseHonor * 20 / 10)
            : baseHonor;
    }

    /// <summary>
    /// The Honor stored when the server writes <paramref name="support"/> in slot 0 and 0 in slots 1 and 2 (one pick a battle).
    /// </summary>
    public static uint Honor(uint baseHonor, ushort support) => Honor(baseHonor, [support, 0, 0]);

    /// <summary>Whether a factor applies, so the stored Honor differs from the base (exactly 38 or 39).</summary>
    public static bool HonorFactor(ushort support) => support is BuddhistScriptures or ConfucianClassics;

    /// <summary>The Results row's Honor byte for the stored Honor <paramref name="honor"/>: at most 255.</summary>
    public static byte ResultsHonor(uint honor) => (byte)Math.Min(ResultsHonorMaximum, honor);

    /// <summary>Whether the client applies special items (configuration wire 36 without bit 0x20); the PvE battles keep it 0.</summary>
    public static bool SpecialEffectsOn(byte wire36) => (wire36 & EquippedItemsOffBit) == 0;

    /// <summary>Whether <paramref name="special"/> is or carries Hua Tuo's Journal (the server's only Journal test).</summary>
    public static bool CarriesJournal(ushort special) => BattleSupportItems.CarriesJournal(special);

    /// <summary>Whether <paramref name="special"/> is or carries the Remedy (48; 16 mixed items, 278 among them).</summary>
    public static bool CarriesRemedy(ushort special) => special != 0 && BattleItemElements.Has(special, Remedy);

    /// <summary>Whether <paramref name="special"/> is or carries Aged Wine (47): the client starts its gauge full.</summary>
    public static bool CarriesAgedWine(ushort special) => special != 0 && BattleItemElements.Has(special, AgedWine);

    public static int ElixirLife(ushort special, int lifeLevel) => BattleSupportItems.ElixirLife(special, Math.Clamp(lifeLevel, 0, 5));

    /// <summary>Whether a fallen body was a named enemy: a group's leader of prototype type 0..7, or a Juggernaut.</summary>
    public static bool IsNamed(bool leader, int prototypeType, bool juggernaut) =>
        juggernaut || leader && prototypeType is >= 0 and <= NamedPrototypeTypeLimit;

    /// <summary>Hook: the prototype type of an id (null: the client's prototypes as loaded).</summary>
    internal static Func<ushort, int?>? PrototypeTypeSeam { get; set; }

    /// <summary>The prototype type the client holds for <paramref name="prototype"/> (byte 9 of LoadData/0002/00000004.bin).</summary>
    public static int PrototypeType(ushort prototype) =>
        PrototypeTypeSeam?.Invoke(prototype) ??
        (Game.CampaignRoomProtocol.Layouts.TryGetPrototype(prototype, out var found) ? found.Type : -1);
}

/// <summary>
/// The special item effects of one player in one PvE battle under <see cref="Configuration.ProgressionTestingRule.Retail"/>: the Elixir's
/// period, the Journal's named enemies already counted and the Remedy's step.
/// </summary>
internal sealed class PveItemEffects
{
    /// <summary>At most this many fallen named enemies are remembered (the Journal heals once each).</summary>
    public const int NamedKept = 512;

    private readonly TimeProvider _clock;
    private readonly HashSet<long> _named = [];
    private long? _elixirFrom, _remedyFrom;

    public PveItemEffects(ushort special, bool specialEffectsOn, TimeProvider clock)
    {
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        Special = special;
        var on = specialEffectsOn && special != 0;
        Elixir = on && RetailItemEffects.ElixirLife(special, 0) > 0;
        Journal = on && RetailItemEffects.CarriesJournal(special);
        Remedy = on && RetailItemEffects.CarriesRemedy(special);
        AgedWine = on && RetailItemEffects.CarriesAgedWine(special);
    }

    /// <summary>The special item of the player's record in the battle's bootstrap (participant wire 20).</summary>
    public ushort Special { get; }

    public bool Elixir { get; }
    public bool Journal { get; }
    public bool Remedy { get; }

    /// <summary>Aged Wine (47) applies.</summary>
    public bool AgedWine { get; }

    /// <summary>Whether any effect of the server applies.</summary>
    public bool Any => Elixir || Journal || Remedy;

    public bool Bound { get; private set; }
    public bool Ended { get; private set; }
    public bool IsDown { get; private set; }

    public int ElixirTicks { get; private set; }
    public int JournalHeals { get; private set; }
    public int RemedySteps { get; private set; }

    /// <summary>The player's event 32 went out (its role is bound): the periods start from now.</summary>
    public void Bind()
    {
        if (Bound || Ended)
            return;
        Bound = true;
        Arm();
    }

    /// <summary>The player fell: no period runs while it is down.</summary>
    public void Down()
    {
        IsDown = true;
        _elixirFrom = _remedyFrom = null;
    }

    /// <summary>The player came back (event 28): a new period from now.</summary>
    public void Up()
    {
        IsDown = false;
        if (Bound && !Ended)
            Arm();
    }

    /// <summary>The battle's end began: nothing more.</summary>
    public void End()
    {
        Ended = true;
        _elixirFrom = _remedyFrom = null;
    }

    private bool Running => Bound && !Ended && !IsDown;

    private void Arm()
    {
        var now = _clock.GetTimestamp();
        _elixirFrom = Elixir ? now : null;
        _remedyFrom = Remedy ? now : null;
    }

    /// <summary>The delay to the next period that is due; null when none runs.</summary>
    public TimeSpan? NextDelay
    {
        get
        {
            if (!Running)
                return null;
            TimeSpan? next = null;
            if (_elixirFrom is { } elixir)
                next = Left(elixir, BattleSupportItems.ElixirInterval);
            if (_remedyFrom is { } remedy && Left(remedy, RetailItemEffects.RemedyInterval) is var step && (next is null || step < next))
                next = step;
            return next;
        }
    }

    private TimeSpan Left(long from, TimeSpan period)
    {
        var left = period - _clock.GetElapsedTime(from);
        return left > TimeSpan.Zero ? left : TimeSpan.Zero;
    }

    /// <summary>The Elixir's Life in the client's units when a period of 2 s ended (the next one starts at once); 0 otherwise.</summary>
    public int ElixirDue(int lifeLevel)
    {
        if (!Running || _elixirFrom is not { } from || _clock.GetElapsedTime(from) < BattleSupportItems.ElixirInterval)
            return 0;
        _elixirFrom = _clock.GetTimestamp();
        ElixirTicks++;
        return RetailItemEffects.ElixirLife(Special, lifeLevel);
    }

    /// <summary>The Remedy's Musou when its step of a second ended (the next one starts at once); 0 otherwise.</summary>
    public int RemedyDue()
    {
        if (!Running || _remedyFrom is not { } from || _clock.GetElapsedTime(from) < RetailItemEffects.RemedyInterval)
            return 0;
        _remedyFrom = _clock.GetTimestamp();
        RemedySteps++;
        return RetailItemEffects.RemedyPerSecond;
    }

    public int JournalDue(long key)
    {
        if (!Journal || !Running || _named.Count >= NamedKept || !_named.Add(key))
            return 0;
        JournalHeals++;
        return BattleSupportItems.HuaTuoLife;
    }

    public static ushort Healed(ushort life, int clientAmount, int serverMaximum, int clientMaximum)
    {
        if (clientAmount <= 0 || life == 0 || life >= serverMaximum)
            return life;
        var amount = Scenario.PveDamage.ToServer(clientAmount, serverMaximum, clientMaximum);
        return (ushort)Math.Min(serverMaximum, life + amount);
    }

    /// <summary>A short line for the bounded trace.</summary>
    public string Describe() =>
        $"special {Special} (Elixir {Elixir}, Journal {Journal}, Remedy {Remedy}; bound {Bound}, down {IsDown}, ended {Ended}; " +
        $"Elixir ticks {ElixirTicks}, Journal heals {JournalHeals}, Remedy steps {RemedySteps})";
}
