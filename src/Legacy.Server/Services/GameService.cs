using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using Legacy.Server.Diagnostics;
using Legacy.Server.Game;
using Legacy.Server.Protocol;
using Legacy.Server.Security;
using Legacy.Server.Transport;

namespace Legacy.Server.Services;

public sealed class GameService : TcpService
{
    private const int ReadBufferLength = 16 * 1024;
    private const int MaximumPacketLength = 60 * 1024;
    private readonly GameProtocolProcessor _processor;
    private readonly GameConnectionRegistry _connections;

    public GameService(
        IPEndPoint endpoint,
        GameProtocolProcessor processor,
        GameConnectionRegistry? connections = null)
        : base("Game", endpoint)
    {
        _processor = processor ?? throw new ArgumentNullException(nameof(processor));
        _connections = connections ?? new GameConnectionRegistry();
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
        using var connectionCancellation =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        connectionCancellation.CancelAfter(TimeSpan.FromHours(2));
        Transport.GameConnectionLifetime.Start(connectionCancellation);
        using var preAuthPlace = Transport.PreAuthDeadline.Connect(Transport.PreAuthService.Game, clientId, connectionCancellation);
        using var pushLink = Transport.GameConnectionLinks.Link(clientId, connectionCancellation);
        var remoteAddress = (client.Client.RemoteEndPoint as IPEndPoint)?.Address ?? IPAddress.None;
        var session = new GameSessionContext(clientId, remoteAddress);
        using var registration = _connections.Register(
            session,
            connectionCancellation.Cancel);
        using var battleSource = Battle.Split.GameSources.Track(session, client.Client, connectionCancellation);
        using var banWatch = Game.BanEnforcement.Active ? Game.BanEnforcement.Watch(session, connectionCancellation) : null;
        var decoder = new FrameDecoder(MaximumPacketLength, ReadBufferLength);
        var readBuffer = new byte[ReadBufferLength];
        LegacySessionCipher? cipher = null;
        using var sendGate = new SemaphoreSlim(1, 1);
        var scheduledSends = new List<Task>();
        // Lets ScenePresence push a peer's arrival, walk, chat and departure to this connection.
        IDisposable? presence = null;
        // testing.progression retail: the close line of the connection (Diagnostics.ConnectionEnd).
        var connectionEnd = Diagnostics.ConnectionEnd.For("Game", clientId);

        try
        {
            while (!connectionCancellation.IsCancellationRequested)
            {
                var received = await stream.ReadAsync(readBuffer, connectionCancellation.Token);
                if (received == 0)
                    return;
                var outerFrames = new List<byte[]>(2);
                decoder.Push(
                    readBuffer.AsSpan(0, received),
                    payload => outerFrames.Add(payload.ToArray()));
                foreach (var outerFrame in outerFrames)
                {
                    if (cipher is null)
                    {
                        cipher = new LegacySessionCipher(agreement.AcceptClientHello(outerFrame));
                        Transport.PreAuthDeadline.KeyExchanged(Transport.PreAuthService.Game, clientId, connectionCancellation);
                        ConsoleLog.Info($"Game[{clientId}] encrypted session established.");
                        var established = cipher;
                        // testing.party retail: a pushed battle launch (6C01) empties the client's party, so its write is told to the
                        // party's delivery (PartyRoster.Watch); off.
                        if (Game.Party.On) presence = ScenePresence.Attach(session, packets => SendFrameAsync(
                            stream, established, sendGate, Game.PartyRoster.Watch(session, new GameOutboundFrame(packets, TimeSpan.Zero)),
                            connectionCancellation.Token)); else
                        presence = ScenePresence.Attach(session, packets => SendFrameAsync(
                            stream, established, sendGate, new GameOutboundFrame(packets, TimeSpan.Zero),
                            connectionCancellation.Token));
                        // testing.party retail: the party's frames reach this connection through its own FIFO (PartyDelivery); off:
                        // nothing.
                        if (Game.Party.On) Game.PartyDelivery.Attach(session, frame => SendFrameAsync(stream, established, sendGate, frame, connectionCancellation.Token));
                        continue;
                    }

                    var incoming = cipher.Decrypt(outerFrame);
                    var packets = new List<byte[]>(2);
                    LengthPrefixedFrames.ParseComplete(
                        incoming,
                        packet => packets.Add(packet.ToArray()),
                        MaximumPacketLength);
                    foreach (var packet in packets)
                    {
                        // A countdown's final state check and write must be ordered against Cancel/withdraw mutations, not just against
                        // other socket writes.
                        GameProtocolResult result;
                        if (Transport.PacketBudget.Active && Transport.PacketBudget.DropsGame(session, packet)) continue; else
                        Transport.GameConnectionLifetime.Touch(connectionCancellation);
                        var characterBefore = session.CharacterId;
                        // testing.preAuthDeadline on: a 00:01 whose admission is in memory may wait for the storage before its handler
                        // (GameLoginStorage), longer than the login's own seconds.
                        if (Transport.PreAuthDeadline.Active && characterBefore <= 0 && _processor.MayAdmit(session, packet)) Transport.PreAuthDeadline.Admitting(Transport.PreAuthService.Game, connectionCancellation);
                        // testing.preAuthScene refuse: before the login only 00:01, 01:01 and 7F:01 run, and a 00:01 without an admission
                        // reads no storage (PreAuthScene).
                        var preAuth = Game.PreAuthScene.On ? Game.PreAuthScene.Route(session, packet, _processor) : Game.PreAuthRoute.AsBefore;
                        if (preAuth == Game.PreAuthRoute.Close) return; else
                        if (preAuth == Game.PreAuthRoute.Handler) await sendGate.WaitAsync(connectionCancellation.Token); else
                        if (Game.GameLoginStorage.Wait && Game.GameLoginStorage.Takes(session, packet)) await Game.GameLoginStorage.EnterAsync(session, packet, sendGate, connectionCancellation.Token); else
                        await sendGate.WaitAsync(connectionCancellation.Token);
                        if (Transport.PacketFaults.Active) result = Transport.PacketFaults.Game(_processor, session, packet, sendGate); else
                        try { result = _processor.Process(session, packet); }
                        finally { sendGate.Release(); }
                        if (characterBefore <= 0 && session.CharacterId > 0) Transport.PreAuthDeadline.Authenticated(Transport.PreAuthService.Game, clientId, connectionCancellation);
                        if (characterBefore != session.CharacterId)
                            Runtime.OnlinePopulation.GameIdentityChanged(session.ConnectionId, session.AccountId, session.CharacterId);
                        Game.PacketHooks.After(_connections, session, characterBefore, packet);
                        if (Runtime.OnlinePlayers.Active) Runtime.OnlinePlayers.AfterGame(session, characterBefore, packet);
                        var opcode = packet.Length >= 2
                            ? BinaryPrimitives.ReadUInt16BigEndian(packet)
                            : (ushort)0;
                        if (connectionEnd is not null) connectionEnd.Packet(opcode);
                        if (Diagnostics.PacketLog.GameActive) Diagnostics.PacketLog.Game(session, clientId, opcode, packet.Length, result.Frames.Count); else
                        ConsoleLog.Info(
                            $"Game[{clientId}] handled 0x{opcode:X4} ({packet.Length} bytes, " +
                            $"{result.Frames.Count} outbound frame(s)).");
                        foreach (var frame in result.Frames)
                        {
                            if (frame.Delay == TimeSpan.Zero)
                            {
                                await SendFrameAsync(
                                    stream,
                                    cipher,
                                    sendGate,
                                    frame,
                                    connectionCancellation.Token);
                            }
                            else
                            {
                                scheduledSends.RemoveAll(task => task.IsCompletedSuccessfully || task.IsCanceled);
                                scheduledSends.Add(SendFrameAfterDelayAsync(
                                    stream,
                                    cipher,
                                    sendGate,
                                    frame,
                                    connectionCancellation.Token));
                            }
                        }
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
            if (connectionEnd is not null) connectionEnd.Close(connectionCancellation.IsCancellationRequested);
            Runtime.OnlinePopulation.GameClosed(session.ConnectionId);
            if (Runtime.OnlinePlayers.Active) Runtime.OnlinePlayers.GameClosed(session);
            presence?.Dispose();
            // testing.friends or testing.party retail: the connection's friends and party presence ends (SocialPresence); off: nothing.
            if (Game.Friends.On || Game.Party.On)
            {
                try
                {
                    Game.SocialPresence.Closed(session, _connections.HasOtherConnectionOf(session));
                }
                catch (Exception exception)
                {
                    ConsoleLog.Warning($"Game[{clientId}] friends and party presence not closed: {exception.Message}");
                }
            }
            // testing.communicationSettings retail: the settings held for the connection's character go with it (CommunicationSettings);
            // off: nothing.
            if (Game.CommunicationSettings.On) Game.CommunicationSettings.Closed(session);
            try
            {
                ArenaResultsPresence.Leave(session.ConnectionId);
            }
            catch (Exception exception)
            {
                ConsoleLog.Warning($"Game[{clientId}] Results departure not shown to the others: {exception.Message}");
            }
            await connectionCancellation.CancelAsync();
            session.FirstBattle.Reset();
            try
            {
                await Task.WhenAll(scheduledSends);
            }
            catch (OperationCanceledException)
            {
            }
            cipher?.Dispose();
        }
    }

    private static async Task SendFrameAfterDelayAsync(
        NetworkStream stream,
        LegacySessionCipher cipher,
        SemaphoreSlim sendGate,
        GameOutboundFrame frame,
        CancellationToken cancellationToken)
    {
        using var countdownCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken, frame.Cancellation);
        try
        {
            await Task.Delay(frame.Delay, countdownCancellation.Token);
            await SendFrameAsync(stream, cipher, sendGate, frame, countdownCancellation.Token);
        }
        catch (OperationCanceledException) when (frame.Cancellation.IsCancellationRequested)
        {
        }
    }

    private static async Task SendFrameAsync(
        NetworkStream stream,
        LegacySessionCipher cipher,
        SemaphoreSlim sendGate,
        GameOutboundFrame frame,
        CancellationToken cancellationToken)
    {
        await sendGate.WaitAsync(cancellationToken);
        try
        {
            if (frame.CanSend is { } canSend && !canSend()) return;
            var aggregate = BuildAggregate(frame.Packets);
            await stream.WriteAsync(
                LengthPrefixedFrames.Encode(cipher.Encrypt(aggregate)),
                cancellationToken);
            // The frame is on the wire: its own after-write step, still under the send gate (GameOutboundFrame.AfterWrite).
            frame.AfterWrite?.Invoke();
        }
        finally
        {
            sendGate.Release();
        }
    }

    private static byte[] BuildAggregate(IReadOnlyList<byte[]> packets)
    {
        if (packets.Count == 0)
            throw new ArgumentException("An outbound Game frame needs at least one packet.", nameof(packets));
        var writer = new NetworkPacketWriter();
        foreach (var packet in packets)
        {
            if (packet.Length is <= 0 or > MaximumPacketLength)
                throw new InvalidDataException("Outbound Game packet length is invalid.");
            writer.WriteUInt16(checked((ushort)packet.Length));
            writer.WriteBytes(packet);
        }
        return writer.ToArray();
    }
}
