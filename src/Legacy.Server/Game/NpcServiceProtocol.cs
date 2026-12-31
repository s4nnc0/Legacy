using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Battle;
using Legacy.Server.Diagnostics;
using Legacy.Server.Domain;
using Legacy.Server.Persistence;
using Legacy.Server.World;

namespace Legacy.Server.Game;

public static class NpcServiceProtocol
{
    private sealed record Selection(
        WorldSnapshot World, int Account, int Character, int Scene, int Target, ushort Task, uint Sequence);

    private static readonly ConditionalWeakTable<GameSessionContext, Selection> Selections = new();

    public static bool TryProcess(
        GameSessionContext session,
        ReadOnlySpan<byte> packet,
        WorldSnapshot world,
        IGameRepository repository,
        ClientWeaponCatalog weapons,
        out GameProtocolResult result)
    {
        result = GameProtocolResult.None;
        if (packet.Length < 2) return false;
        // The private gear-set commands must not reach the ordinary chat relay.
        if (GearSets.TryProcess(session, packet, world, repository, out result) ||
            PrivateChatCommands.TrySuppress(session, packet, out result))
        {
            // Shout normally acknowledges the sender with its own 0504; retain that acknowledgement, but do not call the shout relay.
            if (BinaryPrimitives.ReadUInt16BigEndian(packet) == TownChat.ShoutRequest)
                result = new([GameOutboundFrame.One(TownChat.BuildOwnShout(
                    BinaryPrimitives.ReadInt32BigEndian(packet[2..]), packet[6..^1])), .. result.Frames]);
            return true;
        }
        CityNpcDiagnostics.Observe(session, packet, world);
        if (ScenePresence.TryProcess(session, packet, repository, out result))
            return true;
        if (ScenePresence.TrySelectionMenu(session, packet, out result))
            return true;
        // testing.communicationSettings retail: the settings of a character are asked for at its first packet, and 0322 / 0323
        // (CommunicationSettings); off: 0322 answered empty.
        if (CommunicationSettings.On && CommunicationSettings.TryProcess(session, packet, repository, out result)) return true;
        // testing.playerStatus retail: Status on another player, 0313 (PlayerStatus); off.
        if (PlayerStatus.On && PlayerStatus.TryProcess(session, packet, repository, out result)) return true;
        // testing.houseVisit retail: the Quarters door's menu, 0A08 / 0A09, and in a friend's House its furniture and 142 / 146 View
        // (HouseVisit); off.
        if (HouseVisit.On && HouseVisit.TryProcess(session, packet, world, repository, weapons, out result)) return true;
        // testing.roomChat retail: the chat lines of Battle Preparations, 056E..0574 (RoomChat); off: swallowed.
        if (RoomChat.On && RoomChat.TryProcess(session, packet, repository, out result)) return true;
        // testing.friends or testing.party retail: the menu on another player's body, 0A0F (PlayerMenu); off: 0A11 task -1.
        if ((Friends.On || Party.On) && PlayerMenu.TryProcess(session, packet, out result)) return true;
        // testing.friends retail: the class-04 requests the friends handlers answer (Friends); off.
        if (Friends.On && Friends.TryProcess(session, packet, repository, out result)) return true;
        // testing.party retail: the class-06 requests (Party); off: swallowed.
        if (Party.On && Party.TryProcess(session, packet, repository, out result)) return true;
        // testing.guild retail: the class-0C guild requests (Guild); off.
        if (Guild.On && Guild.TryProcess(session, packet, repository, out result)) return true;
        // testing.emotes retail or all: the emote 0502 and the action 030E of a town (TownEmote); off: swallowed.
        if (TownEmote.On && TownEmote.TryProcess(session, packet, repository, out result)) return true;
        if (TownChat.Retail && TownChat.TryProcess(session, packet, repository, out result))
            return true;
        if (CityMarket.TryProcess(session, packet, world, repository, weapons, out result))
            return true;
        if (CityNpcPopulation.TryProcess(session, packet, world, out result))
        {
            if ((GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(packet) == GameOpcode.NpcInteraction)
                Selections.Remove(session);
            return true;
        }
        var opcode = (GameOpcode)BinaryPrimitives.ReadUInt16BigEndian(packet);
        if (opcode == GameOpcode.NpcInteraction)
        {
            Selections.Remove(session);
            if (packet.Length == 10 && session.AccountId > 0 && session.CharacterId > 0 &&
                session.PendingSceneKey == 0 && session.OutstandingClientScript is null &&
                world.TryGetScene(session.CurrentSceneKey, out var scene))
            {
                var target = BinaryPrimitives.ReadInt32BigEndian(packet[6..]);
                var entry = scene.NpcInteractions.FirstOrDefault(candidate => candidate.Target == target);
                if (entry?.ClientTask is { } task && task >= 0 &&
                    NpcServiceWireCodec.IsSupportedTask((ushort)task))
                {
                    Selections.Add(session, new Selection(world, session.AccountId, session.CharacterId,
                        scene.Key, target, (ushort)task, BinaryPrimitives.ReadUInt32BigEndian(packet[2..])));
                }
            }
            // The existing NPC handler owns the correlated 0A11 and all scripts.
            return false;
        }

        if (opcode is GameOpcode.Login or GameOpcode.GameSync or GameOpcode.SceneInteraction or
            GameOpcode.SceneLoad or GameOpcode.SceneObjectInteraction or GameOpcode.RoomState or
            GameOpcode.SceneFinalization)
        {
            Selections.Remove(session);
            return false;
        }
        if (opcode is not (GameOpcode.SceneTaskData or GameOpcode.SceneTaskAction)) return false;
        if (packet.Length < 8)
        {
            Selections.Remove(session);
            return false;
        }
        var taskId = BinaryPrimitives.ReadUInt16BigEndian(packet[6..]);
        if (!NpcServiceWireCodec.IsSupportedTask(taskId))
        {
            Selections.Remove(session);
            return false;
        }
        var sequence = BinaryPrimitives.ReadUInt32BigEndian(packet[2..]);
        var failure = GameProtocolResult.One(NpcServiceWireCodec.BuildFailure(opcode, unchecked((int)sequence), taskId));
        result = failure;
        if (!IsValidEnvelope(packet, opcode) ||
            !Selections.TryGetValue(session, out var selection) ||
            !ReferenceEquals(selection.World, world) ||
            selection.Account != session.AccountId || selection.Character != session.CharacterId ||
            selection.Scene != session.CurrentSceneKey || session.PendingSceneKey != 0 ||
            session.OutstandingClientScript is not null || selection.Task != taskId ||
            packet[8] != NpcServiceWireCodec.InteractionMode ||
            BinaryPrimitives.ReadInt32BigEndian(packet[9..]) != selection.Target ||
            !IsNewer(sequence, selection.Sequence))
        {
            Selections.Remove(session);
            ConsoleLog.Warning($"Game[{session.ConnectionId}] refused unbound or malformed NPC task {taskId}.");
            return true;
        }
        var character = repository.GetCharacter(session.AccountId, session.CharacterId);
        if (character is null)
        {
            Selections.Remove(session);
            return true;
        }
        Selections.Remove(session);
        Selections.Add(session, selection with { Sequence = sequence });
        if (opcode == GameOpcode.SceneTaskAction)
        {
            // No economy or weapon-lock persistence API exists in IGameRepository.
            ConsoleLog.Warning($"Game[{session.ConnectionId}] NPC task {taskId}: transaction unavailable; inventory unchanged.");
            return true;
        }
        try
        {
            var reply = taskId == NpcServiceWireCodec.LockWeaponsTask
                ? NpcServiceWireCodec.BuildLockWeaponRoster(unchecked((int)sequence), OwnedWeapons(character, weapons))
                : NpcServiceWireCodec.BuildEmptyCatalog(unchecked((int)sequence), taskId);
            result = GameProtocolResult.One(reply);
            ConsoleLog.Info($"Game[{session.ConnectionId}] NPC task {taskId} data: " +
                (taskId == NpcServiceWireCodec.LockWeaponsTask ? "owned weapon roster" : "empty catalog; no transactions enabled") + ".");
        }
        catch (InvalidDataException exception)
        {
            Selections.Remove(session);
            ConsoleLog.Warning($"Game[{session.ConnectionId}] NPC task {taskId} inventory unavailable: {exception.Message}");
        }
        return true;
    }

    private static bool IsNewer(uint candidate, uint previous)
    {
        var distance = unchecked(candidate - previous);
        return distance is > 0 and < 0x80000000;
    }

    private static bool IsValidEnvelope(ReadOnlySpan<byte> packet, GameOpcode opcode)
    {
        if (opcode == GameOpcode.SceneTaskData) return packet.Length == 13;
        if (packet.Length == 13) return true;
        return packet.Length is >= 15 and <= 4096 &&
            BinaryPrimitives.ReadUInt16BigEndian(packet[13..]) == packet.Length - 15;
    }

    private static IReadOnlyList<ArmoryRosterEntry> OwnedWeapons(Character character, ClientWeaponCatalog catalog)
    {
        if (ArmorySlots.Active) { if (character.Weapons.Count > ArmorySlots.Capacity || (character.EquippedWeaponInstanceId != 0 && character.Weapons.All(instance => instance.Id != character.EquippedWeaponInstanceId))) throw new InvalidDataException("Owned weapon count or equipped instance is invalid."); } else
        if (character.Weapons.Count > ClientWeaponCatalog.ArmoryStorageCapacity ||
            (character.EquippedWeaponInstanceId != 0 &&
             character.Weapons.All(instance => instance.Id != character.EquippedWeaponInstanceId)))
            throw new InvalidDataException("Owned weapon count or equipped instance is invalid.");
        var ids = new HashSet<int>();
        return character.Weapons.OrderBy(instance => instance.Id == character.EquippedWeaponInstanceId ? 0 : 1)
            .ThenBy(instance => instance.Id).Select(instance =>
            {
                instance.Validate();
                if (!ids.Add(instance.Id) || !catalog.TryGetReleased(instance.CatalogId, out var definition))
                    throw new InvalidDataException("An owned weapon instance is duplicated, unavailable or unreleased.");
                return new ArmoryRosterEntry(WeaponUsageRule.Project(instance), definition);
            }).ToArray();
    }
}
