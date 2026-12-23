using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Diagnostics;
using Legacy.Server.Persistence;
using Legacy.Server.World;

namespace Legacy.Server.Game;

/// <summary>The Campaign row of the Marshal (task 63) from the town up to its confirmation.</summary>
public static class CampaignEntry
{
    private const int TaskEnvelopeLength = 13; // Opcode, sequence, task, mode, target

    private enum Phase { Described, Listed, Selected }

    private sealed class Entry(WorldSnapshot world, int account, int character, int scene, int target, byte mode)
    {
        public WorldSnapshot World { get; } = world;
        public int Account { get; } = account;
        public int Character { get; } = character;
        public int Scene { get; } = scene;
        public int Target { get; } = target;
        public byte Mode { get; } = mode;
        public Phase Phase { get; set; } = Phase.Described;
        public uint Campaign { get; set; }
    }

    private static readonly ConditionalWeakTable<GameSessionContext, Entry> Entries = new();

    /// <summary>The world the entry describes.</summary>
    public static CampaignWorld World { get; set; } = CampaignWorld.Preview;

    public static bool TryProcess(GameSessionContext session, ReadOnlySpan<byte> packet, WorldSnapshot world,
        IGameRepository repository, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (packet.Length < TaskEnvelopeLength || session.AccountId <= 0 || session.CharacterId <= 0)
            return false;
        var opcode = BinaryPrimitives.ReadUInt16BigEndian(packet);
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        var task = BinaryPrimitives.ReadUInt16BigEndian(packet[6..]);
        var mode = packet[8];
        var target = BinaryPrimitives.ReadInt32BigEndian(packet[9..]);
        if (task != CityNpcMenus.Campaign)
            return false;
        return opcode switch
        {
            CampaignEntryWireCodec.BattleRequest when packet.Length == 13 =>
                TryDescribe(session, world, repository, sequence, mode, target, out result),
            CampaignEntryWireCodec.ListRequest when packet.Length == 14 =>
                List(session, world, repository, sequence, mode, target, out result),
            CampaignEntryWireCodec.SelectRequest when packet.Length == 17 =>
                Select(session, world, sequence, mode, target, BinaryPrimitives.ReadUInt32BigEndian(packet[13..]), out result),
            CampaignEntryWireCodec.ConfirmRequest when packet.Length == 17 =>
                Confirm(session, world, sequence, mode, target, BinaryPrimitives.ReadInt32BigEndian(packet[13..]), out result),
            _ => false,
        };
    }

    /// <summary>
    /// 0801 of the open menu's Campaign row: the positive entry when a Campaign is underway, otherwise the menu keeps its native refusal.
    /// </summary>
    private static bool TryDescribe(GameSessionContext session, WorldSnapshot world, IGameRepository repository,
        int sequence, byte mode, int target, out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (Scenario.ScenarioClosedEntries.Closes(CityNpcMenus.Campaign)) return false;
        if (session.PendingSceneKey != 0 || !CityNpcMenus.TryGetOpen(session, out var menu) ||
            !ReferenceEquals(menu.World, world) || menu.Account != session.AccountId ||
            menu.Character != session.CharacterId || menu.Scene != session.CurrentSceneKey ||
            menu.EntityId != target || !menu.Rows.Contains(CityNpcMenus.Campaign))
            return false;
        var campaigns = World;
        if (campaigns.Underway.Count == 0)
            return false;
        Entries.AddOrUpdate(session, new Entry(world, session.AccountId, session.CharacterId, session.CurrentSceneKey, target, mode));
        result = GameProtocolResult.One(CampaignEntryWireCodec.BuildEntry(sequence, campaigns));
        var force = ForceOf(session, repository);
        ConsoleLog.Info($"Game[{session.ConnectionId}] Campaign row of 0x{target:X8}: {campaigns.Underway.Count} Campaign(s) underway " +
            $"described for Force {force} (rank is not kept by this server, the Lt. Major requirement is not applied).");
        return true;
    }

    private static bool List(GameSessionContext session, WorldSnapshot world, IGameRepository repository,
        int sequence, byte mode, int target, out GameProtocolResult result)
    {
        IReadOnlyList<CampaignEvent> campaigns = [];
        if (TryCurrent(session, world, mode, target, Phase.Described, out var entry))
        {
            campaigns = World.Underway;
            entry.Phase = Phase.Listed;
        }
        else
        {
            Entries.Remove(session);
        }
        var force = ForceOf(session, repository);
        result = GameProtocolResult.One(CampaignEntryWireCodec.BuildList(sequence, campaigns, force));
        ConsoleLog.Info($"Game[{session.ConnectionId}] Campaign list: {campaigns.Count} row(s) " +
            $"[{string.Join(", ", campaigns.Select(campaign => $"{campaign.Id}: battlefield {campaign.Battlefield}, Force {campaign.FirstForce} vs {campaign.SecondForce}"))}].");
        return true;
    }

    private static bool Select(GameSessionContext session, WorldSnapshot world, int sequence, byte mode, int target,
        uint selection, out GameProtocolResult result)
    {
        if (TryCurrent(session, world, mode, target, Phase.Listed, out var entry) && World.TryFind(selection, out var campaign))
        {
            entry.Phase = Phase.Selected;
            entry.Campaign = campaign.Id;
            result = GameProtocolResult.One(CampaignEntryWireCodec.BuildSelection(sequence, GameWireCodec.PlayerEntityId, campaign.Id));
            ConsoleLog.Info($"Game[{session.ConnectionId}] Campaign {campaign.Id} selected (battlefield {campaign.Battlefield}).");
            return true;
        }
        Entries.Remove(session);
        result = GameProtocolResult.One(CampaignEntryWireCodec.BuildSelectionRefusal(sequence));
        ConsoleLog.Info($"Game[{session.ConnectionId}] Campaign selection {selection} refused (0xFFFF1050).");
        return true;
    }

    /// <summary>1702 is sent only from state 3 of task 63 after a positive 1701, with the same envelope fields as 1701.</summary>
    private static bool Confirm(GameSessionContext session, WorldSnapshot world, int sequence, byte mode, int target,
        int characterId, out GameProtocolResult result)
    {
        Entries.TryGetValue(session, out var entry);
        Entries.Remove(session);
        var confirmation = CampaignEntryWireCodec.BuildConfirmation(sequence);
        if (entry is null || !TrySelected(session, world, entry) || !World.TryFind(entry.Campaign, out var campaign))
        {
            result = GameProtocolResult.One(confirmation);
            var found = entry is null ? "no entry" : $"entry phase {entry.Phase}, scene 0x{entry.Scene:X8} (current " +
                $"0x{session.CurrentSceneKey:X8}, pending 0x{session.PendingSceneKey:X8}), mode {entry.Mode}, target 0x{entry.Target:X8}";
            ConsoleLog.Info($"Game[{session.ConnectionId}] Campaign confirmation without a selection " +
                $"(client character field {characterId}, session {session.CharacterId}, mode {mode}, target 0x{target:X8}; {found}); the task closes.");
            return true;
        }
        if (entry.Mode != mode || entry.Target != target)
            ConsoleLog.Warning($"Game[{session.ConnectionId}] Campaign 1702 envelope differs from 1701: mode {mode} (selected {entry.Mode}), " +
                $"target 0x{target:X8} (selected 0x{entry.Target:X8}).");
        var council = CampaignCouncilProtocol.TryAdmit(session, world, campaign);
        // Separate frames, as the task-573 dialogue answer and its 680B (ProcessScriptCompletion).
        result = council is null
            ? GameProtocolResult.One(confirmation)
            : new GameProtocolResult([GameOutboundFrame.One(confirmation), GameOutboundFrame.One(council)]);
        ConsoleLog.Info($"Game[{session.ConnectionId}] Campaign {campaign.Id} confirmed (client character field {characterId}, " +
            $"session {session.CharacterId}); " + (council is null ? "no War Council scene, the task closes in town." : "entering the War Council."));
        return true;
    }

    /// <summary>
    /// Ends the session's entry as a refused 1701 does: a later 1701 or 1702 finds no selection, and the task starts again with 0801.
    /// </summary>
    internal static void Forget(GameSessionContext session) => Entries.Remove(session);

    private static bool TryCurrent(GameSessionContext session, WorldSnapshot world, byte mode, int target, Phase phase,
        out Entry entry)
    {
        return Entries.TryGetValue(session, out entry!) && ReferenceEquals(entry.World, world) &&
               entry.Account == session.AccountId && entry.Character == session.CharacterId &&
               entry.Scene == session.CurrentSceneKey && session.PendingSceneKey == 0 &&
               entry.Target == target && entry.Mode == mode && entry.Phase == phase;
    }

    private static bool TrySelected(GameSessionContext session, WorldSnapshot world, Entry entry) =>
        ReferenceEquals(entry.World, world) && entry.Account == session.AccountId &&
        entry.Character == session.CharacterId && entry.Scene == session.CurrentSceneKey &&
        session.PendingSceneKey == 0 && entry.Phase == Phase.Selected;

    private static byte ForceOf(GameSessionContext session, IGameRepository repository) =>
        repository.GetCharacter(session.AccountId, session.CharacterId)?.Force ?? 0;
}
