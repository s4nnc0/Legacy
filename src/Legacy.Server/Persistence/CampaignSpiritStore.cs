using Legacy.Server.Battle;
using Legacy.Server.Diagnostics;

namespace Legacy.Server.Persistence;

/// <summary>What the storage did with the Spirit of a Campaign battle's record.</summary>
internal enum SpiritGrantKind
{
    /// <summary>One more is held.</summary>
    Given,

    /// <summary>The stack is full: nothing changed.</summary>
    StackFull,

    /// <summary>A new item type with no room for it: nothing changed.</summary>
    NoRoom,

    /// <summary>Not a Spirit with a name: nothing changed.</summary>
    NotASpirit,
}

/// <summary>The Spirit of a Campaign battle's record: what happened, the item, and how many the character holds now.</summary>
public sealed record SpiritGrant
{
    internal SpiritGrant(SpiritGrantKind kind, ushort itemId, int quantity) => (Kind, ItemId, Quantity) = (kind, itemId, quantity);

    internal SpiritGrantKind Kind { get; }

    public ushort ItemId { get; }

    public int Quantity { get; }
}

/// <summary>
/// The Spirit a Campaign battle leaves with its record (<see cref="CampaignBattleEntry.Spirit"/>): one item in the same save or transaction
/// as the record, so the record's own key also keeps the item to once.
/// </summary>
internal static class CampaignSpiritStore
{
    /// <summary>Why nothing can be added, or null.</summary>
    public static SpiritGrantKind? Refusal(ushort item, int held, int types) =>
        !SpiritCampaign.IsSpirit(item) ? SpiritGrantKind.NotASpirit
        : held <= 0 && types >= SpiritCampaign.ItemTypes ? SpiritGrantKind.NoRoom
        : null;

    /// <summary>One line for each Spirit the storage handled, written after its save or transaction.</summary>
    public static void Log(string storage, int characterId, long battleKey, SpiritGrant? grant)
    {
        if (grant is null)
            return;
        ConsoleLog.Info($"Campaign Spirit ({storage}): item {grant.ItemId} for character {characterId} (battle {battleKey}): " + grant.Kind switch
        {
            SpiritGrantKind.Given => $"given with the record, {grant.Quantity} held.",
            SpiritGrantKind.StackFull => $"the stack is full ({grant.Quantity}), nothing added.",
            SpiritGrantKind.NoRoom => $"no room for a new item type ({SpiritCampaign.ItemTypes}), nothing added.",
            _ => "not a Spirit with a name, nothing added.",
        });
    }
}
