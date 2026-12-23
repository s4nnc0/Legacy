using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using Legacy.Server.Diagnostics;
using Legacy.Server.Login;
using Legacy.Server.Security;
using Legacy.Server.Transport;

namespace Legacy.Server.Services;

public sealed class LoginService : TcpService
{
    private const int ReadBufferLength = 16 * 1024;
    private const int MaximumPacketLength = 60 * 1024;
    private readonly LoginProtocolProcessor _processor;

    public LoginService(IPEndPoint endpoint, LoginProtocolProcessor processor)
        : base("Login", endpoint)
    {
        _processor = processor ?? throw new ArgumentNullException(nameof(processor));
    }

    protected override async Task HandleClientAsync(
        long clientId,
        TcpClient client,
        CancellationToken cancellationToken)
    {
        client.NoDelay = true;
        var stream = client.GetStream();
        var agreement = new LegacyKeyAgreement(32);
        await stream.WriteAsync(
            LengthPrefixedFrames.Encode(agreement.CreateServerHello()),
            cancellationToken);

        using var connectionCancellation =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        connectionCancellation.CancelAfter(TimeSpan.FromMinutes(10));
        using var preAuthPlace = Transport.PreAuthDeadline.Connect(Transport.PreAuthService.Login, clientId, connectionCancellation);
        var context = new LoginSessionContext(clientId)
        {
            RetireConnection = () =>
            {
                try
                {
                    connectionCancellation.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }
            }
        };
        var decoder = new FrameDecoder(MaximumPacketLength, ReadBufferLength);
        var readBuffer = new byte[ReadBufferLength];
        LegacySessionCipher? cipher = null;
        // testing.progression retail: the close line of the connection (Diagnostics.ConnectionEnd).
        var connectionEnd = Diagnostics.ConnectionEnd.For("Login", clientId);

        try
        {
            while (!connectionCancellation.IsCancellationRequested)
            {
                LoginLink.Touch(clientId, connectionCancellation);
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
                        Transport.PreAuthDeadline.KeyExchanged(Transport.PreAuthService.Login, clientId, connectionCancellation);
                        ConsoleLog.Info($"Login[{clientId}] encrypted session established.");
                        continue;
                    }

                    var aggregate = cipher.Decrypt(outerFrame);
                    var packets = new List<byte[]>(2);
                    LengthPrefixedFrames.ParseComplete(
                        aggregate,
                        packet => packets.Add(packet.ToArray()),
                        MaximumPacketLength);

                    foreach (var packet in packets)
                    {
                        var opcode = packet.Length >= 2
                            ? BinaryPrimitives.ReadUInt16BigEndian(packet)
                            : (ushort)0;
                        byte[] response;
                        if (connectionEnd is not null) connectionEnd.Packet(opcode);
                        // testing.progression retail: a client crash report on the Login connection is logged and not answered
                        // (Login.LoginCrashReport).
                        if (Configuration.ProgressionRules.Retail && LoginCrashReport.TryLog(context, packet)) continue;
                        if (Transport.PacketBudget.Active && Transport.PacketBudget.DropsLogin(context, opcode, packet.Length)) continue; else
                        try
                        {
                            // testing.clientBuild updated: an older client's 02:04 is answered -42402 and an 01:01 without a passed 02:04
                            // -40142 (Login.ClientBuildCheck).
                            if (ClientBuildCheck.Enforced && ClientBuildCheck.Refusal(context, opcode, packet) is { } refused) response = refused; else
                            if (Runtime.GameControl.RefusesLogins && Runtime.GameControl.Refuses(opcode, packet)) response = Runtime.GameControl.MaintenanceRefusal(context, packet); else
                            if (FailedLoginBudget.Active && FailedLoginBudget.Takes(opcode)) response = await FailedLoginBudget.ProcessAsync(_processor, context, packet, client, connectionCancellation.Token); else
                            if (LoginLimits.Active && LoginLimits.Takes(opcode)) response = await LoginLimits.ProcessAsync(_processor, context, packet, client, connectionCancellation.Token); else
                            if (LoginStoragePolicy.Refuse && LoginStoragePolicy.Takes(opcode)) response = await LoginStoragePolicy.ProcessAsync(_processor, context, packet, connectionCancellation.Token); else
                            if (AccountLoginWorkers.Takes(opcode)) response = await AccountLoginWorkers.ProcessAsync(_processor, context, packet, connectionCancellation.Token); else
                            response = _processor.Process(context, packet);
                        }
                        catch (InvalidDataException exception)
                        {
                            // Never dump login packet contents here: 01:01 carries the account credentials.
                            ConsoleLog.Warning(
                                $"Login[{clientId}] rejected 0x{opcode:X4} " +
                                $"({packet.Length} bytes): {exception.Message}");
                            throw;
                        }
                        if (LoginIpHistory.Active && opcode == (ushort)LoginOpcode.AccountLogin) LoginIpHistory.AfterAccountLogin(context, response, client);
                        if (Runtime.OnlinePlayers.Active) Runtime.OnlinePlayers.AfterLogin(context, opcode, packet, response);
                        if (Runtime.GameControl.Active) Runtime.GameControl.AfterLogin(context, opcode, response);
                        ConsoleLog.Info(
                            $"Login[{clientId}] handled 0x{opcode:X4} ({packet.Length} -> {response.Length} bytes).");
                        var encrypted = cipher.Encrypt(response);
                        await stream.WriteAsync(
                            LengthPrefixedFrames.Encode(encrypted),
                            connectionCancellation.Token);
                    }
                }
            }
        }
        catch (Exception exception) when (connectionEnd is not null && connectionEnd.Fault(exception))
        {
            throw;
        }
        catch (OperationCanceledException) when (connectionCancellation.IsCancellationRequested)
        {
            ConsoleLog.Info($"Login[{clientId}] retired after Game-channel authentication.");
        }
        finally
        {
            if (connectionEnd is not null) connectionEnd.Close(connectionCancellation.IsCancellationRequested);
            if (Runtime.OnlinePlayers.Active) Runtime.OnlinePlayers.LoginClosed(context);
            if (Runtime.GameControl.Active) Runtime.GameControl.LoginClosed(context);
            cipher?.Dispose();
        }
    }
}
