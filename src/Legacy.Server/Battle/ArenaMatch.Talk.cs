using Legacy.Server.Diagnostics;
using Legacy.Server.Game;

namespace Legacy.Server.Battle;

/// <summary>Talk in a battle, which never goes through the town chat (0501/0504).</summary>
public sealed partial class ArenaMatch
{
    public const int ShoutEvent = 20;
    public const int ChatEvent = 21;
    public const int ShoutCount = 0x25;
    public const int ChatBytes = 0x138;
    public const int ChatBodyBits = 4 + 5 + ChatBytes * 8;
    public const byte NoChatTarget = 0x19;

    private int _talkTrace;

    // Read-only placement diagnostic.
    private readonly record struct NpcPositionSample(int X, int Z, int Heading);
    private readonly NpcPositionSample?[] _npcPositionSamples = new NpcPositionSample?[ArenaBattleCodec.RoleCount];

    private void ObserveNpcPositionSample(int participant, ReadOnlySpan<byte> payload, ArenaBattleCodec.ClientEvent item)
    {
        var at = item.BodyOffset;
        if (item.Id == 26 && item.BodyLength >= 37)
        {
            // Movement reports encode x and z in units of four action-coordinate units.
            var x = (int)ArenaBattleCodec.ReadBits(payload, at, 14) * 4;
            var z = (int)ArenaBattleCodec.ReadBits(payload, at + 14, 14) * 4;
            if (x <= 39999 && z <= 39999)
                _npcPositionSamples[participant] = new NpcPositionSample(x, z,
                    (int)ArenaBattleCodec.ReadBits(payload, at + 28, 9));
        }
        else if ((item.Id is 10 or 11 or 12) && item.BodyLength >= 60 &&
                 ArenaBattleCodec.ReadBits(payload, at, 7) == 0)
        {
            // The local player is role 0.
            var x = (int)ArenaBattleCodec.ReadBits(payload, at + 7, 16);
            var z = (int)ArenaBattleCodec.ReadBits(payload, at + 35, 16);
            if (x <= 39999 && z <= 39999)
                _npcPositionSamples[participant] = new NpcPositionSample(x, z,
                    (int)ArenaBattleCodec.ReadBits(payload, at + 51, 9));
        }
        else if (item.Id == 15 && item.BodyLength >= 16 &&
                 ArenaBattleCodec.ReadBits(payload, at, 7) == 0 &&
                 _npcPositionSamples[participant] is { } previous)
        {
            _npcPositionSamples[participant] = previous with
            {
                Heading = (int)ArenaBattleCodec.ReadBits(payload, at + 7, 9),
            };
        }
    }

    private void ReportNpcPosition(int participant, byte channel, Dictionary<long, List<byte[]>> outbound)
    {
        if (channel != 0 && channel != 2)
        {
            ArenaEmblemFeedback(participant, "Use !npcpos in battle Say or Shout.", outbound);
            return;
        }
        if (_down[participant] || _npcPositionSamples[participant] is not { } pose)
        {
            ArenaEmblemFeedback(participant, "Move to the desired position, stop, then type !npcpos.", outbound);
            return;
        }

        // Match layouts store coordinates in action units / 50.
        var heading = ((pose.Heading + 256 + 32) / 64) % 8;
        ArenaEmblemFeedback(participant,
            $"NPC pos: Map {Rules.Map} | Variant {Rules.Variant} | Battlefield {Rules.Battlefield} | " +
            $"Layout {Rules.Map * 8 + Rules.Variant} | X {pose.X / 50} | Z {pose.Z / 50} | Heading {heading}",
            outbound);
        ArenaEmblemFeedback(participant,
            $"Raw position: X {pose.X} | Z {pose.Z} | Heading {pose.Heading}",
            outbound);
    }

    // Private practice switches.
    private bool _practiceFighting;
    private bool PracticeMap => Rules.Mode == ArenaBattleCodec.ArenaMode && (Rules.Map is 1 or 13) && Rules.Variant < 8;
    private bool PracticeAvailable => PracticeMap &&
        Rules.Sources.Any(s => s.Prototype == 104 && s.Team == 2 && s.GroupSize == 1) &&
        !Rules.Sources.Any(s => s.ObjectId is 700 or 701);

    // Two unused neutral indices in these Arena layouts carry the local AI setting.
    private ArenaBattleCodec.Events PracticeModeEvent() =>
        ArenaBattleCodec.LeaderDown(new ArenaBattleCodec.Events(), (ushort)(_practiceFighting ? 701 : 700));

    private void PracticeSwitch(int participant, bool fight, int channel, Dictionary<long, List<byte[]>> outbound)
    {
        if (channel is not (0 or 2) || !PracticeAvailable)
        {
            ArenaEmblemFeedback(participant, "Use Say or Shout in a patched Gate or Cursed Mountain Arena.", outbound);
            return;
        }
        _practiceFighting = fight;
        foreach (var listener in PopulatedSeats(-1))
        {
            Queue(outbound, listener.Participant, PracticeModeEvent());
            ArenaEmblemFeedback(listener.Participant, fight ? "Lu Bu will fight players." : "Lu Bu will stand idle.", outbound);
        }
        ConsoleLog.Info($"LuBuPractice map {Rules.Map} variant {Rules.Variant} p{participant} fighting={fight}");
    }

    // Diagnostic only: inspect the actual match's loaded data and streaming state.
    private void ReportPracticeLuBu(int participant, Dictionary<long, List<byte[]>> outbound)
    {
        const ushort prototypeId = 104;
        ushort[] practiceObjectIds = [648, 581, 669, 591, 619, 573, 687, 593];
        if (!PracticeMap || Rules.Variant >= practiceObjectIds.Length)
            return;
        var objectId = Rules.Map == 13 ? (ushort)688 : practiceObjectIds[Rules.Variant];
        var layouts = Rules.Layouts;
        CampaignMeleeObject? row = null;
        CampaignMeleePrototype? prototype = null;
        if (layouts is not null)
        {
            if (layouts.TryGetObjects(Rules.Map, Rules.Variant, out var rows))
                row = rows.FirstOrDefault(item => item.ObjectId == objectId);
            if (layouts.TryGetPrototype(prototypeId, out var found))
                prototype = found;
        }
        var source = Rules.Sources.FirstOrDefault(item => item.ObjectId == objectId);
        var activeRoles = _npcs.RolesOf(objectId).Where(role => role != 0).ToArray();
        var rowText = row is null ? "missing" : $"id {row.ObjectId}, proto {row.Prototype}, placeholder {row.Placeholder}";
        var protoText = prototype is null ? "missing" : $"type {prototype.Type}, members {prototype.GroupSize}, life {prototype.BaseHealth}";
        var sourceText = source is null ? "NO" : $"YES, proto {source.Prototype}, team {source.Team}, life {source.LeaderHealth}";
        var rolesText = activeRoles.Length == 0 ? "none" : string.Join(",", activeRoles);
        var roleText = activeRoles.Length == 0 ? "none" : string.Join("; ", activeRoles.Select(role =>
        {
            var local = ViewOf(participant).TryLocal(role, out var wire) ? wire.ToString() : "none";
            var observed = role < _npcPlaced.Length && _npcPlaced[role]
                ? $"YES at {_npcPlaces[role].X / 50}/{_npcPlaces[role].Z / 50}" : "NO";
            return $"world {role}, local {local}, client report {observed}";
        }));
        var seatShown = _seatShown[participant]?.ContainsKey(objectId) == true;
        var pos = _positions[participant];
        var lines = new[]
        {
            $"LuBuPractice enabled {PracticeAvailable}, fighting {_practiceFighting}, respawn 5s, drop Imperial Seal",
            $"LuBuDiag: mode {Rules.Mode}, map {Rules.Map}, variant {Rules.Variant}, layout row {rowText}",
            $"LuBuDiag: prototype {protoText}; planned {sourceText}",
            $"LuBuDiag: server pos {pos.X}/{pos.Z}, active roles {rolesText}, views {ViewsOn}, shown {seatShown}",
            $"LuBuDiag: {roleText}",
        };
        foreach (var line in lines)
        {
            ConsoleLog.Info(line);
            ArenaEmblemFeedback(participant, line, outbound);
        }
    }

    /// <summary>The shouts and chat lines of one report, to the seats they reach.</summary>
    private void RelayTalk(int participant, ReadOnlySpan<byte> payload, IReadOnlyList<ArenaBattleCodec.ClientEvent> events,
        Dictionary<long, List<byte[]>> outbound)
    {
        if (Find(participant) is not { } speaker)
            return;
        foreach (var item in events)
            if (item.Id is 10 or 11 or 12 or 15 or 26)
                ObserveNpcPositionSample(participant, payload, item);
        foreach (var item in events)
        {
            if (item.Id == ShoutEvent)
            {
                var shout = ArenaBattleCodec.ReadBits(payload, item.BodyOffset, 6);
                if (shout >= ShoutCount)
                    continue;
                var seats = PopulatedSeats(-1).ToList();
                foreach (var seat in seats)
                    Queue(outbound, seat.Participant, ArenaBattleCodec.Shout(new ArenaBattleCodec.Events(), (byte)shout, (byte)participant));
                if (_talkTrace++ < 60)
                    ConsoleLog.Info($"Arena match {Id}: p{participant} shouted {shout} (event 49 to {seats.Count} seat(s)).");
            }
            else if (item.Id == ChatEvent && item.BodyLength == ChatBodyBits)
            {
                var channel = (byte)ArenaBattleCodec.ReadBits(payload, item.BodyOffset, 4);
                var target = (int)ArenaBattleCodec.ReadBits(payload, item.BodyOffset + 4, 5);
                if (channel is 4 or 8 or 9 or > 12)
                    continue;
                var text = new byte[ChatBytes];
                for (var index = 0; index < ChatBytes; index++)
                    text[index] = (byte)ArenaBattleCodec.ReadBits(payload, item.BodyOffset + 9 + index * 8, 8);
                if (TryHandleArenaEmblem(participant, channel, text, outbound))
                    continue;
                // Arena exit is handled earlier in the report; the emblem handler above handles valid Arena Say attempts.
                if (PrivateChatCommands.Identify(text) is { } command)
                {
                    if (command == "!resetlubu")
                    {
                        if (Rules.Map == 13 && PracticeAvailable && channel is 0 or 2)
                        {
                            PracticeSwitch(participant, false, channel, outbound);
                            foreach (var role in _npcs.RolesOf(688).Where(r => r != 0).ToArray())
                                if (_npcs.TryDamage(role, ushort.MaxValue, _clock(), 0, out _, out var fell, out _, out _, out _) && fell)
                                {
                                    _npcPlaced[role] = false;
                                    BroadcastNpc(role, 0, true, outbound, 688);
                                }
                        }
                        else ArenaEmblemFeedback(participant, "Use Say or Shout in Cursed Mountain Arena.", outbound);
                    }
                    else if (command is "!fightlubu" or "!stoplubu" || (Rules.Map == 13 && command == "!lubustop"))
                        PracticeSwitch(participant, command == "!fightlubu", channel, outbound);
                    else if (command == "!npcpos")
                    {
                        ReportNpcPosition(participant, channel, outbound);
                        if (channel is 0 or 2)
                            ReportPracticeLuBu(participant, outbound);
                    }
                    else
                        ArenaEmblemFeedback(participant, PrivateChatCommands.BattleRefusal(command), outbound);
                    continue;
                }
                // testing.battleTell live: a tell to the own place answers the last one outside the battle (Game.BattleTell).
                if (Game.BattleTell.Live && channel == TellChannel && target == participant)
                {
                    NoteOwnTell(participant, text);
                    continue;
                }
                var listeners = PopulatedSeats(participant).Where(seat => Find(seat.Participant) is { } listener && channel switch
                {
                    1 => seat.Participant == target,
                    2 or 12 => true,
                    _ => listener.Team == speaker.Team,
                }).ToList();
                foreach (var seat in listeners)
                    Queue(outbound, seat.Participant, ArenaBattleCodec.Chat(new ArenaBattleCodec.Events(), channel, (byte)participant, text));
                if (_talkTrace++ < 60)
                    ConsoleLog.Info($"Arena match {Id}: p{participant} chat on channel {channel}" +
                        $"{(channel == 1 ? $" to p{target}" : "")} (event 50 to {listeners.Count} seat(s)).");
            }
        }
    }
}
