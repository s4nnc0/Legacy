using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Legacy.Server.Configuration;
using Legacy.Server.Diagnostics;
using Legacy.Server.Persistence;

namespace Legacy.Server.Game;

/// <summary><see cref="GuildTestingRule"/>: the guild.</summary>
public static partial class Guild
{
    private static volatile GuildTestingRule _rule = GuildTestingRule.Off;

    /// <summary>The rule of every request afterwards (testing.guild, set once at start in both roles).</summary>
    public static GuildTestingRule Rule => _rule;

    /// <summary>The test of the hooks: false under off.</summary>
    public static bool On => _rule != GuildTestingRule.Off;

    /// <summary>Sets the rule; a value outside the enum is refused and the rule stays.</summary>
    public static void Use(GuildTestingRule rule)
    {
        if (!Enum.IsDefined(rule))
            throw new InvalidDataException($"testing.guild must be off or retail; the configuration gives {rule:D}.");
        _rule = rule;
    }

    /// <summary>The start line of testing.guild.</summary>
    public static string StartLine() => _rule == GuildTestingRule.Off
        ? "Guild: Off (no 7105, so the Guild menus stay closed; the class-0C guild requests end unchanged)."
        : "Guild: Retail (7105 at the first town entry, Invite to Guild on a player, leave, disband, roster, appoint, dismiss, expel, delegate and the guild chat; every other class-0C request is refused with 0A04).";

    internal const ushort LeaveRequest = 0x0C02, DisbandRequest = 0x0C04, RosterRequest = 0x0C05, InviteRequest = 0x0C0F,
        ExpelRequest = 0x0C06, DelegateRequest = 0x0C07, AppointRequest = 0x0C15, DismissRequest = 0x0C16,
        WithdrawRequest = 0x0C10, DeclineRequest = 0x0C11, AcceptRequest = 0x0C12, JoinGuildRequest = 0x0C26;

    /// <summary>The client's codes of these requests.</summary>
    internal const int NotInGuild = unchecked((int)0xFFFF0EF3), MayNotInvite = unchecked((int)0xFFFF0EE8), SameGuild = unchecked((int)0xFFFF0EE7),
        OtherGuild = unchecked((int)0xFFFF0EE6), Full = unchecked((int)0xFFFF0EFA), LeftLately = unchecked((int)0xFFFF0ECF),
        NoAuthority = unchecked((int)0xFFFF0EAD), OtherForce = Party.OtherCamp, TargetInviting = Party.TargetInviting, ConnectionLost = Party.ConnectionLost,
        CannotRespond = Party.CannotRespond, TargetReplying = Party.TargetReplying, TooFar = Party.TooFar, NotWithThat = Party.NotWithThat,
        NotThere = Party.NotThere, OwnRequestOpen = Party.OwnRequestOpen, Unable = CityMainCommands.UnableToProcess;

    /// <summary>The reason of 7104 for an invitation taken back, run out, or of a guild that ended.</summary>
    internal const int Retracted = 1;

    /// <summary>The lines of requests this class answers with a fault: ten per ten seconds, the rest counted.</summary>
    internal static readonly FaultLineBudget Lines = new(10, TimeSpan.FromSeconds(10));

    internal static Action? LineProbe { get; set; }

    private sealed class Writes
    {
        public readonly Queue<long> At = new(GuildRules.RequestsPerWindow);
    }

    private static readonly ConditionalWeakTable<GameSessionContext, Writes> Written = new();

    /// <summary>A guild request this module answers, ahead of the town handlers; false leaves it to them.</summary>
    public static bool TryProcess(GameSessionContext session, ReadOnlySpan<byte> packet, IGameRepository repository, out GameProtocolResult result)
    {
        ArgumentNullException.ThrowIfNull(session);
        result = GameProtocolResult.None;
        SocialPresence.HookProbe?.Invoke("Guild.TryProcess", session.ConnectionId);
        if (!On || packet.Length < 6 || session.AccountId <= 0 || session.CharacterId <= 0)
            return false;
        ArgumentNullException.ThrowIfNull(repository);
        var opcode = BinaryPrimitives.ReadUInt16BigEndian(packet);
        if (!Takes(opcode, packet))
            return false;
        if (GuildChat.Takes(opcode))
        {
            GuildChat.Say(session, packet, repository);
            return true;
        }
        var sequence = BinaryPrimitives.ReadInt32BigEndian(packet[2..]);
        var length = opcode switch
        {
            LeaveRequest or DisbandRequest => 6,
            RosterRequest or InviteRequest or DeclineRequest or AcceptRequest or ExpelRequest or DelegateRequest or DismissRequest => 10,
            AppointRequest => 11,
            WithdrawRequest => 14,
            _ => 0,
        };
        if (packet.Length != length)
        {
            Fault(length == 0
                ? $"guild: Game[{session.ConnectionId}] 0x{opcode:X4} is not served."
                : $"guild: Game[{session.ConnectionId}] 0x{opcode:X4} of {packet.Length} bytes (its builder gives {length}).");
            result = One(sequence, Unable);
            return true;
        }
        // Withdraw and No read no storage and only close what is open, so they are never refused for their number.
        if (opcode is not (WithdrawRequest or DeclineRequest) && !AdmitRequest(session))
        {
            Fault($"guild: Game[{session.ConnectionId}] 0x{opcode:X4} over {GuildRules.RequestsPerWindow} in {GuildRules.RequestWindow.TotalSeconds:0} s.");
            // A Yes past the limit still ends the invitation, which the target's client has dropped from its list.
            if (opcode == AcceptRequest)
                Decline(session, sequence, BinaryPrimitives.ReadInt32BigEndian(packet[6..]));
            result = One(sequence, Unable);
            return true;
        }
        var id = packet.Length >= 10 ? BinaryPrimitives.ReadInt32BigEndian(packet[6..]) : 0;
        try
        {
            result = opcode switch
            {
                InviteRequest => Invite(session, sequence, id, repository),
                WithdrawRequest => Withdraw(session, sequence, BinaryPrimitives.ReadInt32BigEndian(packet[10..])),
                DeclineRequest => Decline(session, sequence, id),
                AcceptRequest => Accept(session, sequence, id, repository),
                RosterRequest => Roster(session, sequence, id, repository),
                LeaveRequest => Leave(session, sequence, repository),
                AppointRequest => Change(session, opcode, sequence, id, GuildStep.Appoint, packet[10], repository),
                DismissRequest => Change(session, opcode, sequence, id, GuildStep.Dismiss, 0, repository),
                ExpelRequest => Change(session, opcode, sequence, id, GuildStep.Expel, 0, repository),
                DelegateRequest => Change(session, opcode, sequence, id, GuildStep.Delegate, 0, repository),
                _ => Disband(session, sequence, repository),
            };
        }
        catch (Exception exception) when (IsStorageFault(exception))
        {
            Fault($"guild: Game[{session.ConnectionId}] 0x{opcode:X4}: the storage did not answer ({exception.GetType().Name}).");
            result = One(sequence, Unable);
        }
        return true;
    }

    /// <summary>
    /// 0C01, 0C13, 0C18 and 0C26 that no menu took (<see cref="CityCourtyard"/> answers them only in the general's and the Administrator's
    /// own): 0A04 with 0xFFFF1514, so the client's input is not held.
    /// </summary>
    public static bool TryRefuse(GameSessionContext session, ReadOnlySpan<byte> packet, out GameProtocolResult result)
    {
        ArgumentNullException.ThrowIfNull(session);
        result = GameProtocolResult.None;
        if (!On || packet.Length < 6 || session.AccountId <= 0 || session.CharacterId <= 0)
            return false;
        var opcode = BinaryPrimitives.ReadUInt16BigEndian(packet);
        if (opcode is not (CityCourtyardWireCodec.GuildFormRequest or CityNpcMenus.CreateGuildRequest or
            CityCourtyardWireCodec.GuildNameRequest or JoinGuildRequest))
            return false;
        Fault($"guild: Game[{session.ConnectionId}] 0x{opcode:X4} outside its menu.");
        result = One(BinaryPrimitives.ReadInt32BigEndian(packet[2..]), Unable);
        return true;
    }

    /// <summary>
    /// The requests of <see cref="TryProcess"/>: class 0C without those of the two menus and the scene data, 0A0B of the rows 434 and 435,
    /// and the guild lines.
    /// </summary>
    private static bool Takes(ushort opcode, ReadOnlySpan<byte> packet) => opcode switch
    {
        CityCourtyardWireCodec.GuildFormRequest or CityNpcMenus.CreateGuildRequest or CityCourtyardWireCodec.GuildNameRequest or JoinGuildRequest => false,
        (ushort)GameOpcode.SceneData => false,
        (ushort)GameOpcode.SceneTaskData => packet.Length >= 8 && BinaryPrimitives.ReadUInt16BigEndian(packet[6..]) is 434 or 435,
        _ => opcode >> 8 == 0x0C || GuildChat.Takes(opcode),
    };

    /// <summary>Counts a request of the connection.</summary>
    private static bool AdmitRequest(GameSessionContext session)
    {
        var writes = Written.GetOrCreateValue(session).At;
        var now = GuildRegistry.Clock();
        // The requests of one connection follow one another; the lock keeps the count right if two ever overlap.
        lock (writes)
        {
            while (writes.TryPeek(out var first) && now - first >= (long)GuildRules.RequestWindow.TotalMilliseconds)
                writes.Dequeue();
            if (writes.Count >= GuildRules.RequestsPerWindow)
                return false;
            writes.Enqueue(now);
            return true;
        }
    }

    /// <summary>A failure of the storage a request answers with 0xFFFF1514.</summary>
    internal static bool IsStorageFault(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException;

    /// <summary>0A04; a negative code with sequence 0 would end any running task of the client, so it is 0 then.</summary>
    private static GameProtocolResult One(int sequence, int code) =>
        GameProtocolResult.One(GuildWire.BuildResult(sequence, sequence == 0 ? 0 : code));

    private static GameProtocolResult Refuse(GameSessionContext session, ushort opcode, int sequence, int code)
    {
        Note($"guild: Game[{session.ConnectionId}] 0x{opcode:X4} refused with 0x{code:X8}.");
        return One(sequence, code);
    }

    /// <summary>One line of a finished request, outside every lock.</summary>
    internal static void Note(string line)
    {
        LineProbe?.Invoke();
        ConsoleLog.Info(line);
    }

    internal static void Fault(string line)
    {
        LineProbe?.Invoke();
        if (Lines.Admit(line) is { } admitted)
            ConsoleLog.Warning(admitted);
    }
}
