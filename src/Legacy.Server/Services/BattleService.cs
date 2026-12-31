using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using Legacy.Server.Battle;
using Legacy.Server.Diagnostics;
using Legacy.Server.Game;
using Legacy.Server.Security;
using Legacy.Server.Transport;

namespace Legacy.Server.Services;

public sealed class BattleService : TcpService
{
    private const int ReadBufferLength = 16 * 1024;
    private const int MaximumPacketLength = BattleTransportFrames.MaximumEncryptedFrameLength;
    private static readonly TimeSpan SourceRetirementDelay = TimeSpan.FromSeconds(1);
    private readonly BattleProtocolProcessor _processor;
    private readonly GameConnectionRegistry _gameConnections;
    private readonly TimeProvider _timeProvider;
    private readonly bool _traceTutorialActions;

    public BattleService(
        IPEndPoint endpoint,
        BattleProtocolProcessor processor,
        GameConnectionRegistry gameConnections,
        TimeProvider? timeProvider = null,
        bool traceTutorialActions = false)
        : base("Battle", endpoint)
    {
        _processor = processor ?? throw new ArgumentNullException(nameof(processor));
        _gameConnections = gameConnections ??
            throw new ArgumentNullException(nameof(gameConnections));
        _timeProvider = timeProvider ?? TimeProvider.System;
        _traceTutorialActions = traceTutorialActions;
    }

    protected override async Task HandleClientAsync(
        long clientId,
        TcpClient client,
        CancellationToken cancellationToken)
    {
        client.NoDelay = true;
        var stream = client.GetStream();
        var agreement = new LegacyKeyAgreement(16);
        await stream.WriteAsync(
            LengthPrefixedFrames.Encode(agreement.CreateServerHello()),
            cancellationToken);
        var remoteAddress = (client.Client.RemoteEndPoint as IPEndPoint)?.Address ??
            IPAddress.None;
        var session = new BattleSessionContext(clientId, remoteAddress, _timeProvider, _traceTutorialActions);
        var decoder = new FrameDecoder(MaximumPacketLength, ReadBufferLength);
        var readBuffer = new byte[ReadBufferLength];
        LegacySessionCipher? cipher = null;
        Task<int>? pendingRead = null;
        IDisposable? retirement = null;
        // Every encrypted write goes through this gate: Arena pushes from other players' connections share the cipher.
        var wire = SeatWire.Open(clientId);
        using var sendGate = new SemaphoreSlim(1, 1);
        IDisposable? pushes = null;
        using var connectionCancellation =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var preAuthPlace = Transport.PreAuthDeadline.Connect(Transport.PreAuthService.Battle, clientId, connectionCancellation);
        using var banWatch = Game.BanEnforcement.Active ? Game.BanEnforcement.Watch(session, connectionCancellation) : null;
        var connectionToken = connectionCancellation.Token;
        // testing.progression retail: the close line of the connection and its 0x65 world reports by event byte (Diagnostics.ConnectionEnd,
        // Diagnostics.BattleEventTally).
        var connectionEnd = Diagnostics.ConnectionEnd.For("Battle", clientId);
        var worldReports = Diagnostics.BattleEventTally.ForConnection();

        async Task SendResultAsync(BattleProtocolResult result)
        {
            if (cipher is null)
                throw new InvalidOperationException("Battle result cannot precede key agreement.");
            for (var responseIndex = 0;
                 responseIndex < result.Packets.Count;
                 responseIndex++)
            {
                if (responseIndex == result.DelayedPacketIndex)
                    await Task.Delay(result.Delay, connectionToken);
                var response = result.Packets[responseIndex];
                await sendGate.WaitAsync(connectionToken);
                try
                {
                    if (wire is not null) response = wire.Pass(response);
                    await stream.WriteAsync(
                        BattleTransportFrames.EncodeResponse(cipher, response),
                        connectionToken);
                }
                finally
                {
                    sendGate.Release();
                }
            }
            if (SourceRetirement.TryDetach(result.RetireSource, _gameConnections, SourceRetirementDelay, clientId, connectionCancellation, cancellationToken)) return;
            if (result.RetireSource is { } admission)
            {
                await Task.Delay(SourceRetirementDelay, connectionToken);
                if (!_gameConnections.TryRetire(admission))
                {
                    throw new InvalidDataException(
                        "Battle bootstrap lost its exact source Game connection.");
                }
            }
        }

        try
        {
            while (!connectionToken.IsCancellationRequested)
            {
                BattleLink.Touch(clientId, connectionCancellation, realRead: pendingRead is null);
                pendingRead ??= stream.ReadAsync(
                    readBuffer.AsMemory(), connectionToken).AsTask();

                int received;
                var remaining = session.NextScheduledUpdate;
                if (remaining is null)
                {
                    received = await pendingRead;
                    pendingRead = null;
                }
                else if (remaining <= TimeSpan.Zero)
                {
                    var timeoutResult = BattleScheduledUpdatePump.Process(_processor, session);
                    if (timeoutResult.Packets.Count > 0)
                    {
                        LogScheduledUpdate(session);
                        await SendResultAsync(timeoutResult);
                    }
                    continue;
                }
                else
                {
                    using var deadlineCancellation =
                        CancellationTokenSource.CreateLinkedTokenSource(connectionToken);
                    var deadline = Task.Delay(
                        remaining.Value,
                        _timeProvider,
                        deadlineCancellation.Token);
                    _ = await Task.WhenAny(pendingRead, deadline);

                    // Prefer a completed read at the boundary.
                    if (pendingRead.IsCompleted)
                    {
                        deadlineCancellation.Cancel();
                        received = await pendingRead;
                        pendingRead = null;
                    }
                    else
                    {
                        await deadline;
                        var timeoutResult = BattleScheduledUpdatePump.Process(_processor, session);
                        if (timeoutResult.Packets.Count > 0)
                        {
                            LogScheduledUpdate(session);
                            await SendResultAsync(timeoutResult);
                        }
                        continue;
                    }
                }

                if (received == 0)
                    return;
                var frames = new List<byte[]>(2);
                decoder.Push(
                    readBuffer.AsSpan(0, received),
                    payload => frames.Add(payload.ToArray()));
                foreach (var frame in frames)
                {
                    if (cipher is null)
                    {
                        cipher = new LegacySessionCipher(agreement.AcceptClientHello(frame));
                        Transport.PreAuthDeadline.KeyExchanged(Transport.PreAuthService.Battle, clientId, connectionCancellation);
                        ConsoleLog.Info($"Battle[{clientId}] encrypted session established.");
                        var established = cipher;
                        pushes = ArenaBattleChannel.Attach(clientId, async packets =>
                        {
                            await sendGate.WaitAsync(connectionToken);
                            try
                            {
                                if (wire is not null) packets = wire.Pass(packets);
                                await BattleWrites.SendAsync(stream, established, packets, connectionToken);
                            }
                            finally
                            {
                                sendGate.Release();
                            }
                        });
                        continue;
                    }
                    var incoming = cipher.Decrypt(frame);
                    var packets = new List<byte[]>(2);
                    LengthPrefixedFrames.ParseComplete(
                        incoming,
                        packet => packets.Add(packet.ToArray()),
                        MaximumPacketLength);
                    foreach (var packet in packets)
                    {
                        var result = _processor.Process(session, packet);
                        if (connectionEnd is not null) connectionEnd.Packet(packet.Length >= 2 ? BinaryPrimitives.ReadUInt16BigEndian(packet) : (ushort)0);
                        if (worldReports is not null) worldReports.Count(packet, result.Packets.Count);
                        if (retirement is null && session.Admission is { } onlineAdmission)
                            Runtime.OnlinePopulation.BattleAdmitted(clientId, onlineAdmission.AccountId);
                        if (Runtime.OnlinePlayers.Active && retirement is null && session.Admission is not null) Runtime.OnlinePlayers.BattleAdmitted(session);
                        if (retirement is null && session.Admission is not null) Transport.PreAuthDeadline.Authenticated(Transport.PreAuthService.Battle, clientId, connectionCancellation);
                        if (retirement is null && session.Admission is { } admission)
                            if (BattleRetireClose.Active) retirement = BattleConnectionRetirement.Register(admission.CharacterId, clientId, BattleRetireClose.For(clientId, connectionCancellation)); else
                            retirement = BattleConnectionRetirement.Register(
                                admission.CharacterId, clientId, connectionCancellation.Cancel);
                        var opcode = packet.Length >= 2
                            ? BinaryPrimitives.ReadUInt16BigEndian(packet)
                            : (ushort)0;
                        // The client sends a class-65 world report every 12 frames and at every motion change; those without an answer are
                        // not logged one by one.
                        if (Diagnostics.PacketLog.BattleActive) Diagnostics.PacketLog.BattleLine(session, clientId, packet, opcode, result.Packets.Count); else
                        if ((packet.Length == 0 || packet[0] != 0x65 || result.Packets.Count > 0) && PacketLog.Battle(packet))
                            ConsoleLog.Info(
                                $"Battle[{clientId}] handled 0x{opcode:X4} ({packet.Length} bytes, " +
                                $"{result.Packets.Count} response packet(s)).");
                        await SendResultAsync(result);
                    }
                }
            }
        }
        catch (Exception exception) when (connectionEnd is not null && connectionEnd.Fault(exception))
        {
            throw;
        }
        finally
        {
            if (worldReports is not null) worldReports.Log(clientId);
            if (connectionEnd is not null) connectionEnd.Close(connectionCancellation.IsCancellationRequested);
            Runtime.OnlinePopulation.BattleClosed(clientId);
            if (Runtime.OnlinePlayers.Active) Runtime.OnlinePlayers.BattleClosed(session);
            pushes?.Dispose();
            // testing.battleTell live: the place of this connection in its battle ends (Game.BattleTell.Seats.cs).
            if (BattleTell.Live) BattleTell.SeatClosed(session);
            wire?.Close();
            retirement?.Dispose();
            connectionCancellation.Cancel();
            if (pendingRead is not null)
            {
                try
                {
                    _ = await pendingRead;
                }
                catch (Exception exception) when (
                    exception is OperationCanceledException or IOException or ObjectDisposedException)
                {
                    // The one outstanding socket read is expected to end here.
                }
            }
            cipher?.Dispose();
        }
    }

    private static void LogScheduledUpdate(BattleSessionContext session)
    {
        if (session.Outcome == TutorialBattleOutcome.TimedOut)
            ConsoleLog.Warning($"Battle[{session.ConnectionId}] tutorial time expired; sending failure result.");
        else
            ConsoleLog.Info($"Battle[{session.ConnectionId}] tutorial presentation advanced (Phase: {session.Mission?.Phase}).");
    }
}
