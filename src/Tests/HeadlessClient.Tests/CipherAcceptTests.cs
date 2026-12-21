#pragma warning disable CA2000, CA1832, CA2022 // tests: keys and sessions live as long as the test
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using AwesomeAssertions;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Packets;
using QuantumCore.Core.Packets;
using QuantumCore.HeadlessClient;
using QuantumCore.Networking.Cipher;
using Xunit;

namespace HeadlessClient.Tests;

/// <summary>The headless client with a server that negotiates and then does what a server must not</summary>
public class CipherAcceptTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task ASecondAccept_EndsTheConnection_WithoutAnUnexpectedExceptionAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var options = new CipherClientOptions("r", false, key, key);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();

        var server = Task.Run(async () =>
        {
            using var tcp = await listener.AcceptTcpClientAsync(ct);
            var stream = tcp.GetStream();
            var phase = new GcPhase { Phase = EPhase.LOGIN };
            var bytes = new byte[phase.GetSize()];
            phase.Serialize(bytes);
            await stream.WriteAsync(bytes, ct);

            var hello = new byte[CipherConstants.HelloSize];
            await stream.ReadExactlyAsync(hello, ct);
            using var local = CipherKeyAgreement.CreateEphemeral();
            var accept = new CipherAccept
                { Fingerprint = CipherSigning.KeyFingerprint(key), Point = CipherKeyAgreement.ExportPoint(local) };
            var transcript = CipherSigning.Transcript(CipherService.Game, "r", CipherServerMode.Optional, hello,
                CipherSigning.AcceptSignedBytes(accept));
            accept.Signature = CipherSigning.Sign(key, transcript);
            CipherSession.TryCreate(local, hello[3..], transcript, CipherRole.Server, out var session).Should().BeTrue();
            using var owned = session!;

            // the accept and the empty record, then a sealed accept: what only a server that is wrong would send
            var wire = CipherSigning.Wire(accept);
            var empty = new byte[CipherConstants.RecordOverhead];
            session!.TrySeal([], empty, out _).Should().BeTrue();
            await stream.WriteAsync((byte[])[.. wire, .. empty], ct);
            var second = new byte[wire.Length + CipherConstants.RecordOverhead];
            session.TrySeal(wire, second, out _).Should().BeTrue();
            await stream.WriteAsync(second, ct);
            await stream.ReadAsync(new byte[1], ct); // until the client closes
        }, ct);

        // the second accept can end the connection while ConnectAsync still runs, or after it: both are the end expected
        var wait = async () =>
        {
            await using var bot = await PacketConnection.ConnectAsync("game", (IPEndPoint)listener.LocalEndpoint,
                QuantumCore.HeadlessClient.HeadlessClient.GetPacketReader(QuantumCore.HeadlessClient.HeadlessClient.MODE_GAME),
                (_, _, _) => { }, Limit, options, CipherService.Game, ct);
            await bot.WaitForAsync<GcPhase>(p => p.Phase == EPhase.GAME, Limit, ct);
        };
        // refused during the connect (the key agreement fails) or after it (the connection is closed)
        var thrown = (await wait.Should().ThrowAsync<Exception>()).Which;
        (thrown is IOException or CryptographicException).Should().BeTrue(thrown.ToString());
        (thrown.InnerException is ArgumentNullException).Should().BeFalse(thrown.ToString());
        await server.WaitAsync(Limit, ct);
    }

    [Fact]
    public async Task AServerThatNeverAnswersTheHello_GetsNothingMoreFromTheClientAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var options = new CipherClientOptions("r", false, key, key);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var extra = -1;

        var server = Task.Run(async () =>
        {
            using var tcp = await listener.AcceptTcpClientAsync(ct);
            var stream = tcp.GetStream();
            var phase = new GcPhase { Phase = EPhase.LOGIN };
            var bytes = new byte[phase.GetSize()];
            phase.Serialize(bytes);
            await stream.WriteAsync(bytes, ct);
            var hello = new byte[CipherConstants.HelloSize];
            await stream.ReadExactlyAsync(hello, ct);
            // no accept: what does the client send, if anything, until it gives up and closes?
            var buffer = new byte[256];
            extra = 0;
            int read;
            while ((read = await stream.ReadAsync(buffer, ct)) > 0) extra += read;
        }, ct);

        var connect = () => PacketConnection.ConnectAsync("game", (IPEndPoint)listener.LocalEndpoint,
            QuantumCore.HeadlessClient.HeadlessClient.GetPacketReader(QuantumCore.HeadlessClient.HeadlessClient.MODE_GAME),
            (_, _, _) => { }, TimeSpan.FromSeconds(1), options, CipherService.Game, ct);

        await connect.Should().ThrowAsync<Exception>();
        await server.WaitAsync(Limit, ct);
        extra.Should().Be(0, "no login, no ping, nothing before the keys are confirmed");
    }
}
