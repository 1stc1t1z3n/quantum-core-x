#pragma warning disable CA2000, CA2213 // tests: the keys and streams live as long as the test
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using QuantumCore;
using QuantumCore.API;
using QuantumCore.API.Packets;
using QuantumCore.API.Packets.Skills;
using QuantumCore.Core.Packets;
using QuantumCore.HeadlessClient;
using QuantumCore.Networking;
using QuantumCore.Networking.Cipher;
using Xunit;

namespace E2E;

/// <summary>ADR-005, PR 2: the negotiated cipher end to end, with a server of each mode and keys made for each run</summary>
public abstract class CipherServerFixture(CipherPolicy mode, TimeSpan? loginTimeout = null, Action<CipherOptions>? limits = null)
    : IAsyncLifetime
{
    public const string Realm = "e2e-realm";
    private readonly string _dir = Directory.CreateTempSubdirectory("qc-cipher-").FullName;
    private readonly ECDsa _authKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly ECDsa _gameKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    public TestServer Server { get; private set; } = null!;

    /// <summary>What a client of this realm knows (the manifest, in production)</summary>
    public CipherClientOptions Client => new(Realm, mode == CipherPolicy.Required, _authKey, _gameKey);

    public async ValueTask InitializeAsync()
    {
        var auth = Path.Combine(_dir, "auth.pem");
        var game = Path.Combine(_dir, "game.pem");
        await File.WriteAllTextAsync(auth, _authKey.ExportPkcs8PrivateKeyPem());
        await File.WriteAllTextAsync(game, _gameKey.ExportPkcs8PrivateKeyPem());
        Server = new TestServer
        {
            Hosting = (name, opts) =>
            {
                opts.Cipher = new CipherOptions
                {
                    Mode = mode, Realm = Realm, KeyFile = name == HostingOptions.MODE_AUTH ? auth : game,
                };
                limits?.Invoke(opts.Cipher);
                if (loginTimeout is { } timeout) opts.LoginTimeout = timeout;
            },
        };
        await Server.InitializeAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await Server.DisposeAsync();
        _authKey.Dispose();
        _gameKey.Dispose();
        Directory.Delete(_dir, true);
    }
}

public sealed class OptionalCipherServer : CipherServerFixture
{
    public OptionalCipherServer() : base(CipherPolicy.Optional)
    {
    }
}

public sealed class ShortTimeoutCipherServer : CipherServerFixture
{
    public ShortTimeoutCipherServer() : base(CipherPolicy.Optional, TimeSpan.FromSeconds(1))
    {
    }
}

/// <summary>Six handshakes for an address and almost no refill: the burst is all a test gets</summary>
public sealed class LimitedCipherServer : CipherServerFixture
{
    public const int Burst = 6;

    public LimitedCipherServer() : base(CipherPolicy.Optional, limits: o => { o.PerIpBurst = Burst; o.PerIpPerSecond = 0.001; o.CheapCost = 0.5; })
    {
    }
}

public sealed class RequiredCipherServer : CipherServerFixture
{
    public RequiredCipherServer() : base(CipherPolicy.Required)
    {
    }
}

public sealed class CipherOptionalTests(OptionalCipherServer fixture) : IClassFixture<OptionalCipherServer>
{
    [Fact]
    public async Task ClientWithTheCipher_LogsInAndPlaysEncryptedAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var server = fixture.Server;
        await server.CreateAccountAsync("cifrado");
        await using var bot = await HeadlessClient.ConnectAsync(server.Auth, server.Game, "cifrado",
            TestServer.Password, fixture.Client, cancellationToken: ct);
        await bot.CreateOrSelectCharacterAsync("Cifrado", QuantumCore.API.Game.Types.Players.EPlayerClassGendered.SURA_MALE, ct);
        await bot.EnterGameAsync(ct);
        await bot.WaitForAsync<SkillLevels>(null, HeadlessClient.DefaultTimeout, ct);

        // a round trip inside the cipher
        await bot.ChatAsync("/cifra", ct);
        await bot.WaitForAsync<ChatOutcoming>(m => m.Message.Contains("cifra"), HeadlessClient.DefaultTimeout, ct);
        bot.PacketLog.Should().Contain(e => e.Packet is CipherAccept && e.Connection == "auth");
        bot.PacketLog.Should().Contain(e => e.Packet is CipherAccept && e.Connection == "game");
    }

    [Fact]
    public async Task ClientWithoutTheCipher_StillEntersAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, _) = await fixture.Server.EnterGameAsync("emclaro", "EmClaro", ct);
        await using var _ = bot;
        bot.PacketLog.Should().NotContain(e => e.Packet is CipherAccept);
    }

    [Fact]
    public async Task ServerWithAnotherKey_IsRefused_BeforeTheLoginIsSentAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var wrong = fixture.Client with { AuthKey = other };
        var connect = () => HeadlessClient.ConnectAsync(fixture.Server.Auth, fixture.Server.Game, "admin",
            TestServer.Password, wrong, cancellationToken: ct);
        await connect.Should().ThrowAsync<CryptographicException>();
    }

    [Fact]
    public async Task OtherRealm_IsRefusedAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var wrong = fixture.Client with { Realm = "another-realm" };
        var connect = () => HeadlessClient.ConnectAsync(fixture.Server.Auth, fixture.Server.Game, "admin",
            TestServer.Password, wrong, cancellationToken: ct);
        await connect.Should().ThrowAsync<CryptographicException>();
    }

    [Fact]
    public async Task ARecordThatIsAlteredClosesTheConnection_AndNothingReachesTheHandlersAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var wire = await RawCipherClient.ConnectAsync(fixture.Server.Game, fixture.Client, CipherService.Game, ct);
        // a valid record first, which is answered: only the changed bit can close the connection
        await wire.SendRecordAsync([StateCheck], false, ct);
        (await wire.ReadRecordAsync(ct))[0].Should().Be(StateCheckReply);
        await wire.SendRecordAsync([StateCheck], true, ct);
        (await wire.ClosedWithoutAReplyAsync(ct)).Should().BeTrue();
    }

    [Fact]
    public async Task ARepeatedRecordClosesTheConnectionAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var wire = await RawCipherClient.ConnectAsync(fixture.Server.Game, fixture.Client, CipherService.Game, ct);
        var record = await wire.SendRecordAsync([StateCheck], false, ct);
        (await wire.ReadRecordAsync(ct))[0].Should().Be(StateCheckReply);
        await wire.SendBytesAsync(record, ct); // the same bytes again
        (await wire.ClosedWithoutAReplyAsync(ct)).Should().BeTrue();
    }

    private const byte StateCheck = 0xCE;
    private const byte StateCheckReply = 0xD2;

    [Fact]
    public async Task ARequestBeforeTheHandshake_ClosesTheConnectionAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        using var raw = new TcpClient();
        await raw.ConnectAsync(fixture.Server.Game, ct);
        var stream = raw.GetStream();
        var hello = new CipherHello { Point = CipherKeyAgreement.ExportPoint(CipherKeyAgreement.CreateEphemeral()) };
        await stream.WriteAsync(CipherSigning.Wire(hello), ct); // the server's handshake is not answered yet
        (await RawCipherClient.DrainAsync(stream, ct)).Should().BeTrue();
    }

    [Fact]
    public async Task ARequestAfterAnotherPacket_ClosesTheConnectionAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        using var raw = new TcpClient();
        await raw.ConnectAsync(fixture.Server.Game, ct);
        var stream = raw.GetStream();
        await RawCipherClient.HandshakeAsync(stream, ct);
        var pong = new Pong();
        var bytes = new byte[pong.GetSize()];
        pong.Serialize(bytes);
        await stream.WriteAsync(bytes, ct); // a packet that is not the handshake or the StateCheck: the window is shut
        var hello = new CipherHello { Point = CipherKeyAgreement.ExportPoint(CipherKeyAgreement.CreateEphemeral()) };
        await stream.WriteAsync(CipherSigning.Wire(hello), ct);
        (await RawCipherClient.DrainAsync(stream, ct)).Should().BeTrue();
    }

    [Fact]
    public async Task AStateCheckBeforeTheRequest_DoesNotShutTheWindowAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var wire = await RawCipherClient.ConnectAsync(fixture.Server.Game, fixture.Client, CipherService.Game, ct,
            async stream =>
            {
                await stream.WriteAsync(new byte[] { 0xCE }, ct);
                var reply = new byte[9]; // D2 01 00 00 00 port ONLINE 01, in the clear
                await stream.ReadExactlyAsync(reply, ct);
                reply[0].Should().Be(0xD2);
            });
        // the keys came, and a record opens
        await wire.SendRecordAsync([StateCheck], false, ct);
        (await wire.ReadRecordAsync(ct))[0].Should().Be(StateCheckReply);
    }

    [Fact]
    public async Task ASecondHello_ClosesTheConnectionAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var wire = await RawCipherClient.ConnectAsync(fixture.Server.Auth, fixture.Client, CipherService.Auth, ct);
        await wire.SendRecordAsync(CipherSigning.Wire(new CipherHello { Point = CipherKeyAgreement.ExportPoint(CipherKeyAgreement.CreateEphemeral()) }),
            false, ct);
        (await wire.ClosedAsync(ct)).Should().BeTrue();
    }

    [Fact]
    public async Task AHelloWithBytesBehindIt_ClosesTheConnectionAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        using var raw = new TcpClient();
        await raw.ConnectAsync(fixture.Server.Auth, ct);
        var stream = raw.GetStream();
        await RawCipherClient.HandshakeAsync(stream, ct);
        var hello = new CipherHello { Point = CipherKeyAgreement.ExportPoint(CipherKeyAgreement.CreateEphemeral()) };
        await stream.WriteAsync((byte[])[.. CipherSigning.Wire(hello), 1, 2, 3], ct);
        (await RawCipherClient.DrainAsync(stream, ct)).Should().BeTrue();
    }

    [Fact]
    public async Task AHelloWithAnInvalidPoint_ClosesTheConnectionAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        using var raw = new TcpClient();
        await raw.ConnectAsync(fixture.Server.Auth, ct);
        var stream = raw.GetStream();
        await RawCipherClient.HandshakeAsync(stream, ct);
        await stream.WriteAsync(CipherSigning.Wire(new CipherHello { Point = new byte[65] }), ct);
        (await RawCipherClient.DrainAsync(stream, ct)).Should().BeTrue();
    }

    [Fact]
    public async Task AHelloWithReservedFlags_ClosesTheConnectionAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        using var raw = new TcpClient();
        await raw.ConnectAsync(fixture.Server.Auth, ct);
        var stream = raw.GetStream();
        await RawCipherClient.HandshakeAsync(stream, ct);
        var hello = new CipherHello { Flags = 0x80, Point = CipherKeyAgreement.ExportPoint(CipherKeyAgreement.CreateEphemeral()) };
        await stream.WriteAsync(CipherSigning.Wire(hello), ct);
        (await RawCipherClient.DrainAsync(stream, ct)).Should().BeTrue();
    }
}

public sealed class CipherLoginTimeoutTests(ShortTimeoutCipherServer fixture) : IClassFixture<ShortTimeoutCipherServer>
{
    [Fact]
    public async Task ARequestThatStopsHalfWay_FallsToTheLoginTimeoutAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        using var raw = new TcpClient();
        await raw.ConnectAsync(fixture.Server.Game, ct);
        var stream = raw.GetStream();
        await RawCipherClient.HandshakeAsync(stream, ct);
        var hello = new CipherHello { Point = CipherKeyAgreement.ExportPoint(CipherKeyAgreement.CreateEphemeral()) };
        await stream.WriteAsync(CipherSigning.Wire(hello).AsMemory(0, 30), ct);
        (await RawCipherClient.DrainAsync(stream, ct)).Should().BeTrue();
    }

    [Fact]
    public async Task ARequestThatIsAnsweredAndThenTheClientStops_FallsToTheLoginTimeoutAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var wire = await RawCipherClient.ConnectAsync(fixture.Server.Game, fixture.Client, CipherService.Game, ct);
        (await wire.ClosedAsync(ct)).Should().BeTrue();
    }
}

public sealed class CipherRequiredTests(RequiredCipherServer fixture) : IClassFixture<RequiredCipherServer>
{
    [Fact]
    public async Task ClientWithTheCipher_EntersAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var server = fixture.Server;
        await server.CreateAccountAsync("exigido");
        await using var bot = await HeadlessClient.ConnectAsync(server.Auth, server.Game, "exigido",
            TestServer.Password, fixture.Client, cancellationToken: ct);
        await bot.CreateOrSelectCharacterAsync("Exigido", QuantumCore.API.Game.Types.Players.EPlayerClassGendered.SURA_MALE, ct);
        await bot.EnterGameAsync(ct);
        await bot.WaitForAsync<SkillLevels>(null, HeadlessClient.DefaultTimeout, ct);
    }

    [Fact]
    public async Task ClientWithoutTheCipher_CannotLogInAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var connect = () => HeadlessClient.ConnectAsync(fixture.Server.Auth, fixture.Server.Game, "admin",
            TestServer.Password, cancellationToken: ct);
        await connect.Should().ThrowAsync<Exception>();
        fixture.Server.Logs.Should().Contain(l => l.Contains("cipher negotiation refused"));
    }

    [Fact]
    public async Task LoginToTheGame_ThenLeaving_ThenEnteringAgain_StayEncryptedOnBothServersAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var server = fixture.Server;
        await server.CreateAccountAsync("regressa");
        Guid accountId = default;
        for (var entry = 0; entry < 2; entry++)
        {
            // the server is Required: it does not let a client without the cipher get past the login, so each entry is encrypted
            await using (var bot = await HeadlessClient.ConnectAsync(server.Auth, server.Game, "regressa",
                             TestServer.Password, fixture.Client, cancellationToken: ct))
            {
                await bot.CreateOrSelectCharacterAsync("Regressa", QuantumCore.API.Game.Types.Players.EPlayerClassGendered.SURA_MALE, ct);
                await bot.EnterGameAsync(ct);
                await bot.WaitForAsync<SkillLevels>(null, HeadlessClient.DefaultTimeout, ct);
                await bot.ChatAsync("/cifra", ct);
                await bot.WaitForAsync<ChatOutcoming>(m => m.Message.Contains("cifra"), HeadlessClient.DefaultTimeout, ct);
                bot.PacketLog.Should().ContainSingle(e => e.Packet is CipherAccept && e.Connection == "auth");
                bot.PacketLog.Should().ContainSingle(e => e.Packet is CipherAccept && e.Connection == "game");
                accountId = server.Player("Regressa").Player.AccountId;
            }

            // the logout saves the player and ends its session; only then can the account enter again
            await TestServer.WaitUntilAsync(async () =>
                server.World.GetPlayer("Regressa") is null &&
                await server.Services.GetRequiredService<ICacheManager>().Shared.ExistsAsync($"account:token:{accountId}") == 0,
                "the logout of Regressa ended its session", ct);
        }
    }

    [Fact]
    public async Task StateCheck_IsAnsweredInTheClearAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(fixture.Server.Game, ct);
        var stream = tcp.GetStream();
        await stream.WriteAsync(new byte[] { 0xCE }, ct);
        var port = fixture.Server.Game.Port;
        byte[] expected = [0xD2, 1, 0, 0, 0, (byte)port, (byte)(port >> 8), (byte)QuantumCore.API.Game.Types.EServerStatus.ONLINE, 1];
        var received = new List<byte>();
        var buffer = new byte[256];
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(HeadlessClient.DefaultTimeout);
        while (received.ToArray().AsSpan().IndexOf(expected) < 0)
        {
            var read = await stream.ReadAsync(buffer, timeout.Token);
            read.Should().BePositive("the server answers before closing");
            received.AddRange(buffer[..read]);
        }
    }
}

public sealed class CipherHandshakeLimitTests(LimitedCipherServer fixture) : IClassFixture<LimitedCipherServer>
{
    private static readonly IPAddress Other = IPAddress.Parse("127.0.0.2");

    private async Task<bool> NegotiatesAsync(IPAddress? from, CancellationToken ct)
    {
        try
        {
            await using var wire = await RawCipherClient.ConnectAsync(fixture.Server.Game, fixture.Client, CipherService.Game, ct,
                from: from);
            return true;
        }
        catch (Exception e) when (e is EndOfStreamException or IOException)
        {
            return false; // the server closed the connection without an accept
        }
    }

    [Fact]
    public async Task ManyHandshakesAtOnceFromOneAddress_AreLimited_AndAnotherAddressStillEntersAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        // only a client bound to another loopback address can be a second address: that has to work here for the test to say anything
        using (var probe = new TcpClient(new IPEndPoint(Other, 0)))
        {
            await probe.ConnectAsync(fixture.Server.Game, ct);
            ((IPEndPoint)probe.Client.LocalEndPoint!).Address.Should().Be(Other);
        }

        var results = await Task.WhenAll(Enumerable.Range(0, 30).Select(_ => NegotiatesAsync(null, ct)));
        results.Count(x => x).Should().Be(LimitedCipherServer.Burst, "the address had its burst and nothing back in this time");
        fixture.Server.Logs.Should().Contain(l => l.Contains("cipher negotiation refused (over the limit of handshakes"));

        // the address is out of handshakes now, whatever it asks for...
        (await NegotiatesAsync(null, ct)).Should().BeFalse();
        // ...and another one has its own
        (await NegotiatesAsync(Other, ct)).Should().BeTrue();
        (await NegotiatesAsync(null, ct)).Should().BeFalse("the first address stays refused: it was the limit of its address, not a server that stopped answering");
    }
}

public sealed class CipherOffTests(TestServer server) : IClassFixture<TestServer>
{
    [Fact]
    public async Task HelloToAServerWithTheCipherOff_ClosesTheConnection_AsAnUnknownHeaderDoesAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        using var raw = new TcpClient();
        await raw.ConnectAsync(server.Auth, ct);
        var stream = raw.GetStream();
        await RawCipherClient.HandshakeAsync(stream, ct);
        var hello = new CipherHello { Point = CipherKeyAgreement.ExportPoint(CipherKeyAgreement.CreateEphemeral()) };
        await stream.WriteAsync(CipherSigning.Wire(hello), ct);
        (await RawCipherClient.DrainAsync(stream, ct)).Should().BeTrue();
    }
}

/// <summary>A client that does the negotiation by hand, to send what a client never would</summary>
internal sealed class RawCipherClient : IAsyncDisposable
{
    private readonly TcpClient _tcp;
    private readonly NetworkStream _stream;
    private readonly CipherSession _session;

    private RawCipherClient(TcpClient tcp, CipherSession session)
    {
        _tcp = tcp;
        _stream = tcp.GetStream();
        _session = session;
    }

    public static async Task<RawCipherClient> ConnectAsync(System.Net.IPEndPoint endpoint, CipherClientOptions options,
        CipherService service, CancellationToken ct, Func<NetworkStream, Task>? beforeTheHello = null,
        IPAddress? from = null)
    {
        var tcp = from is null ? new TcpClient() : new TcpClient(new IPEndPoint(from, 0));
        await tcp.ConnectAsync(endpoint, ct);
        var stream = tcp.GetStream();
        await HandshakeAsync(stream, ct);
        if (beforeTheHello is not null) await beforeTheHello(stream);
        var local = CipherKeyAgreement.CreateEphemeral();
        var hello = new CipherHello { Point = CipherKeyAgreement.ExportPoint(local) };
        var helloWire = CipherSigning.Wire(hello);
        await stream.WriteAsync(helloWire, ct);
        var accept = new byte[CipherConstants.AcceptSize + CipherConstants.RecordOverhead];
        await stream.ReadExactlyAsync(accept, ct);
        var parsed = (CipherAccept)await CipherAccept.DeserializeFromStreamAsync(new MemoryStream(accept[1..CipherConstants.AcceptSize]));
        var key = service == CipherService.Auth ? options.AuthKey : options.GameKey;
        var transcript = CipherSigning.Transcript(service, options.Realm,
            options.Required ? CipherServerMode.Required : CipherServerMode.Optional, helloWire,
            CipherSigning.AcceptSignedBytes(parsed));
        CipherSigning.Verify(key, transcript, parsed.Signature).Should().BeTrue();
        CipherSession.TryCreate(local, parsed.Point, transcript, CipherRole.Client, out var session).Should().BeTrue();
        session!.TryOpen(accept.AsSpan(CipherConstants.AcceptSize), new byte[1], out _).Should().BeTrue("the first record");
        return new RawCipherClient(tcp, session);
    }

    /// <summary>Answers the server's handshake until the phase comes: what a client does before anything else</summary>
    public static async Task HandshakeAsync(NetworkStream stream, CancellationToken ct)
    {
        var buffer = new byte[13];
        while (true)
        {
            await stream.ReadExactlyAsync(buffer.AsMemory(0, 1), ct);
            if (buffer[0] == 0xFD) // a phase (0xFD, phase): the handshake phase first, then the one after it
            {
                await stream.ReadExactlyAsync(buffer.AsMemory(0, 1), ct);
                if ((QuantumCore.API.Game.Types.EPhase)buffer[0] != QuantumCore.API.Game.Types.EPhase.HANDSHAKE) return;
                continue;
            }

            buffer[0].Should().Be(0xFF);
            await stream.ReadExactlyAsync(buffer.AsMemory(1, 12), ct);
            var handshake = (GcHandshake)await GcHandshake.DeserializeFromStreamAsync(new MemoryStream(buffer[1..]));
            var answer = PacketConnection.AnswerHandshake(handshake);
            var bytes = new byte[answer.GetSize()];
            answer.Serialize(bytes);
            await stream.WriteAsync(bytes, ct);
        }
    }

    public async Task<byte[]> SendRecordAsync(byte[] plain, bool alter, CancellationToken ct)
    {
        var record = new byte[plain.Length + CipherConstants.RecordOverhead];
        _session.TrySeal(plain, record, out _).Should().BeTrue();
        if (alter) record[2] ^= 1;
        await _stream.WriteAsync(record, ct);
        return record;
    }

    public async Task SendBytesAsync(byte[] bytes, CancellationToken ct) => await _stream.WriteAsync(bytes, ct);

    /// <summary>What is in the next record of the server</summary>
    public async Task<byte[]> ReadRecordAsync(CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        var head = new byte[CipherConstants.LengthSize];
        await _stream.ReadExactlyAsync(head, timeout.Token);
        CipherSession.TryReadLength(head, _session.NextMayBeEmpty, out var length).Should().BeTrue();
        var record = new byte[length + CipherConstants.RecordOverhead];
        head.CopyTo(record, 0);
        await _stream.ReadExactlyAsync(record.AsMemory(head.Length), timeout.Token);
        var plain = new byte[length];
        _session.TryOpen(record, plain, out _).Should().BeTrue();
        return plain;
    }

    /// <summary>True when the server closes the connection and sends nothing more before it</summary>
    public async Task<bool> ClosedWithoutAReplyAsync(CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(4)); // before the first Ping (5 s)
        try
        {
            return await _stream.ReadAsync(new byte[1], timeout.Token) == 0;
        }
        catch (IOException)
        {
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    public Task<bool> ClosedAsync(CancellationToken ct) => DrainAsync(_stream, ct);

    /// <summary>True when the server closes the connection (what it still sends is read and dropped)</summary>
    public static async Task<bool> DrainAsync(NetworkStream stream, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        var buffer = new byte[256];
        try
        {
            while (await stream.ReadAsync(buffer, timeout.Token) > 0)
            {
            }

            return true;
        }
        catch (IOException)
        {
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    public ValueTask DisposeAsync()
    {
        _session.Dispose();
        _tcp.Dispose();
        return ValueTask.CompletedTask;
    }
}
