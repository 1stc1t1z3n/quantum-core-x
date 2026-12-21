#pragma warning disable CA2000 // tests: the keys and sessions live as long as the test
using System.Net;
using System.Security.Cryptography;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using QuantumCore;
using QuantumCore.Core.Networking;
using QuantumCore.Networking.Cipher;
using Xunit;

namespace Core.Tests;

/// <summary>ADR-005, PR 2: the server's key, the negotiation and the limits of the key agreement</summary>
public sealed class CipherNegotiatorTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("qc-neg-").FullName;
    private static readonly IPAddress Ip = IPAddress.Parse("192.0.2.1");

    public void Dispose() => Directory.Delete(_dir, true);

    private string Pem(ECDsa? key = null)
    {
        var path = Path.Combine(_dir, Guid.NewGuid() + ".pem");
        File.WriteAllText(path, (key ?? ECDsa.Create(ECCurve.NamedCurves.nistP256)).ExportPkcs8PrivateKeyPem());
        return path;
    }

    private static HostingOptions Hosting(string? keyFile, CipherPolicy mode = CipherPolicy.Optional,
        Action<CipherOptions>? change = null)
    {
        var options = new HostingOptions { Cipher = new CipherOptions { Mode = mode, Realm = "r", KeyFile = keyFile } };
        change?.Invoke(options.Cipher);
        return options;
    }

    private static CipherNegotiator Create(string keyFile, CipherPolicy mode = CipherPolicy.Optional,
        Action<CipherOptions>? change = null, TimeProvider? time = null) =>
        CipherNegotiator.Create(Hosting(keyFile, mode, change), HostingOptions.MODE_GAME, NullLogger.Instance, time)!;

    private static CipherHello Hello(byte flags = 0) => new()
        { Flags = flags, Point = CipherKeyAgreement.ExportPoint(CipherKeyAgreement.CreateEphemeral()) };

    [Fact]
    public void Off_HasNoNegotiator_AndNeedsNoKey()
    {
        CipherNegotiator.Create(Hosting(null, CipherPolicy.Off), HostingOptions.MODE_GAME, NullLogger.Instance)
            .Should().BeNull();
    }

    [Theory]
    [InlineData(CipherPolicy.Optional)]
    [InlineData(CipherPolicy.Required)]
    public void WithoutAKey_TheStartFails_WithAMessageThatNamesTheOption(CipherPolicy mode)
    {
        var create = () => CipherNegotiator.Create(Hosting(null, mode), HostingOptions.MODE_GAME, NullLogger.Instance);
        create.Should().Throw<InvalidOperationException>().WithMessage("*Hosting:game:Cipher*KeyFile*");
    }

    [Fact]
    public void AKeyThatIsNotUsable_FailsTheStart_WithoutSayingWhatIsInTheFile()
    {
        var bad = Path.Combine(_dir, "bad.pem");
        File.WriteAllText(bad, "-----BEGIN PRIVATE KEY-----\nsecret-looking-text\n-----END PRIVATE KEY-----\n");
        var notPem = () => Create(bad);
        notPem.Should().Throw<InvalidOperationException>().Which.Message.Should().NotContain("secret-looking");
        var missing = () => Create(Path.Combine(_dir, "nope.pem"));
        missing.Should().Throw<InvalidOperationException>().WithMessage("*cannot be read*");
        using var p384 = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        var wrongCurve = () => Create(Pem(p384));
        wrongCurve.Should().Throw<InvalidOperationException>().WithMessage("*P-256*");
    }

    [Fact]
    public void AFileWithThePublicKeyOnly_FailsTheStart_WithAClearMessage()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var path = Path.Combine(_dir, "public.pem");
        File.WriteAllText(path, key.ExportSubjectPublicKeyInfoPem());
        var create = () => Create(path);
        create.Should().Throw<InvalidOperationException>().WithMessage("*KeyFile*private key*");
    }

    [Fact]
    public async Task Negotiation_AnswersWithASignatureTheClientVerifies_AndBothSidesTalkAsync()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var negotiator = Create(Pem(key), CipherPolicy.Required);
        using var local = CipherKeyAgreement.CreateEphemeral();
        var hello = new CipherHello { Flags = 1, Point = CipherKeyAgreement.ExportPoint(local) };

        var result = await negotiator.NegotiateAsync(hello, Ip, CancellationToken.None);

        result.Should().NotBeNull();
        var (accept, server) = result!.Value;
        var transcript = CipherSigning.Transcript(CipherService.Game, "r", CipherServerMode.Required,
            CipherSigning.Wire(hello), CipherSigning.AcceptSignedBytes(accept));
        CipherSigning.Verify(key, transcript, accept.Signature).Should().BeTrue();
        accept.Fingerprint.Should().Equal(CipherSigning.KeyFingerprint(key));
        // the client's side derives the same keys: what the server seals, it opens
        CipherSession.TryCreate(local, accept.Point, transcript, CipherRole.Client, out var client).Should().BeTrue();
        var record = new byte[3 + CipherConstants.RecordOverhead];
        server.TrySeal([1, 2, 3], record, out _).Should().BeTrue();
        client!.TryOpen(record, new byte[8], out var n).Should().BeTrue();
        n.Should().Be(3);
        server.Dispose();
        client.Dispose();
    }

    [Fact]
    public async Task TheEphemeralKeyOfTheServer_IsNewEachTimeAsync()
    {
        using var negotiator = Create(Pem());
        var hello = Hello();
        var a = await negotiator.NegotiateAsync(hello, Ip, CancellationToken.None);
        var b = await negotiator.NegotiateAsync(hello, Ip, CancellationToken.None);
        a!.Value.Accept.Point.Should().NotEqual(b!.Value.Accept.Point);
    }

    [Theory]
    [InlineData(0, 0x80)] // reserved flag bits
    [InlineData(2, 0)] // a version we do not speak
    public async Task AHelloWithReservedFlagsOrAnotherVersion_IsRefusedAsync(byte version, byte flags)
    {
        using var negotiator = Create(Pem());
        var hello = Hello(flags);
        if (version != 0) hello.Version = version;
        (await negotiator.NegotiateAsync(hello, Ip, CancellationToken.None)).Should().BeNull();
    }

    [Fact]
    public async Task AHelloWithAnInvalidPoint_IsRefused_AndCostsLessAsync()
    {
        using var negotiator = Create(Pem(), change: o => { o.PerIpBurst = 10; o.CheapCost = 0.5; }, time: new FakeTimeProvider());
        for (var i = 0; i < 20; i++)
        {
            (await negotiator.NegotiateAsync(new CipherHello { Point = new byte[65] }, Ip, CancellationToken.None))
                .Should().BeNull();
        }

        // 20 cheap refusals took 10 of the address's 10: the next hello is out of its budget though it is valid
        (await negotiator.NegotiateAsync(Hello(), Ip, CancellationToken.None)).Should().BeNull();
        // another address is not affected
        (await negotiator.NegotiateAsync(Hello(), IPAddress.Parse("192.0.2.9"), CancellationToken.None)).Should().NotBeNull();
    }

    // --- the limiter

    private static CipherOptions Limits(Action<CipherOptions>? change = null)
    {
        var options = new CipherOptions { Mode = CipherPolicy.Optional, Realm = "r", KeyFile = "x" };
        change?.Invoke(options);
        return options;
    }

    [Fact]
    public void PerIp_TakesTheBurst_ThenWaitsForTheRefill()
    {
        var time = new FakeTimeProvider();
        using var limiter = new HandshakeLimiter(Limits(o => { o.PerIpBurst = 5; o.PerIpPerSecond = 2; }), time);
        for (var i = 0; i < 5; i++) limiter.TryTake(Ip, 1).Should().BeTrue();
        limiter.TryTake(Ip, 1).Should().BeFalse();
        time.Advance(TimeSpan.FromSeconds(1)); // two back
        limiter.TryTake(Ip, 1).Should().BeTrue();
        limiter.TryTake(Ip, 1).Should().BeTrue();
        limiter.TryTake(Ip, 1).Should().BeFalse();
    }

    [Fact]
    public void ARestartOf1000Players_IsNotRefused_EvenWithManyBehindOneAddress()
    {
        var time = new FakeTimeProvider();
        using var limiter = new HandshakeLimiter(Limits(), time); // the defaults
        // 1000 players, an auth and a game connection each; 30 of them behind one address, the others in twos
        for (var i = 0; i < 30 * 2; i++) limiter.TryTake(IPAddress.Parse("198.51.100.1"), 1).Should().BeTrue();
        for (var player = 30; player < 1000; player++)
        {
            var ip = IPAddress.Parse($"10.{player / 250}.{player % 250}.1");
            limiter.TryTake(ip, 1).Should().BeTrue($"player {player}, auth");
            limiter.TryTake(ip, 1).Should().BeTrue($"player {player}, game");
        }
    }

    [Fact]
    public void AGlobalPartIsKeptForAddressesThatUsedLittle()
    {
        var time = new FakeTimeProvider();
        using var limiter = new HandshakeLimiter(
            Limits(o => { o.GlobalBurst = 100; o.GlobalPerSecond = 1; o.PerIpBurst = 100; o.ReservedFraction = 0.25; }), time);
        var heavy = IPAddress.Parse("203.0.113.1");
        for (var i = 0; i < 60; i++) limiter.TryTake(heavy, 1); // above half of its own now
        // the heavy one takes the global bucket down to the reserve (25), no further
        var taken = 0;
        while (limiter.TryTake(heavy, 1)) taken++;
        taken.Should().BeLessThan(40);
        // an address that used little still gets in, from the reserve
        limiter.TryTake(IPAddress.Parse("203.0.113.77"), 1).Should().BeTrue();
    }

    [Fact]
    public void TheTableOfAddresses_ForgetsTheOnesThatAreFullAgain()
    {
        var time = new FakeTimeProvider();
        using var limiter = new HandshakeLimiter(Limits(o => { o.PerIpBurst = 4; o.PerIpPerSecond = 4; }), time);
        for (var i = 0; i < 100; i++) limiter.TryTake(IPAddress.Parse($"10.0.0.{i + 1}"), 1);
        limiter.Tracked.Should().Be(100);
        time.Advance(TimeSpan.FromMinutes(2));
        limiter.TryTake(IPAddress.Parse("10.9.9.9"), 1);
        limiter.Tracked.Should().BeLessThan(5);
    }

    [Fact]
    public async Task AtMostTheCeilingOfAgreementsRunAtOnce_TheOthersWaitAsync()
    {
        using var limiter = new HandshakeLimiter(Limits(o => o.MaxConcurrentHandshakes = 2));
        (await limiter.EnterAsync(TimeSpan.FromSeconds(1), CancellationToken.None)).Should().BeTrue();
        (await limiter.EnterAsync(TimeSpan.FromSeconds(1), CancellationToken.None)).Should().BeTrue();
        (await limiter.EnterAsync(TimeSpan.FromMilliseconds(50), CancellationToken.None)).Should().BeFalse();
        limiter.Leave();
        (await limiter.EnterAsync(TimeSpan.FromSeconds(1), CancellationToken.None)).Should().BeTrue();
    }

    [Fact]
    public void TheTable_HasACeiling_ItForgetsTheFullOnesAtIt_AndRefusesWhenNoneIsFull()
    {
        var time = new FakeTimeProvider();
        using var limiter = new HandshakeLimiter(
            Limits(o => { o.MaxTrackedAddresses = 50; o.PerIpBurst = 10; o.PerIpPerSecond = 1; }), time);
        for (var i = 0; i < 50; i++) limiter.TryTake(IPAddress.Parse($"10.1.0.{i + 1}"), 1).Should().BeTrue();
        // all 50 have used a token: none is full, a new address is refused (and the known ones still work)
        limiter.TryTake(IPAddress.Parse("10.2.0.1"), 1).Should().BeFalse();
        limiter.Tracked.Should().Be(50);
        limiter.TryTake(IPAddress.Parse("10.1.0.1"), 1).Should().BeTrue();
        // a second later they are full again: the table forgets them to make room, before the minute is over
        time.Advance(TimeSpan.FromSeconds(1));
        limiter.TryTake(IPAddress.Parse("10.2.0.1"), 1).Should().BeTrue();
        limiter.Tracked.Should().BeLessThan(50);
    }

    [Fact]
    public async Task ManyAddresses_AtOnce_NeverGrowTheTableOverItsCeilingByMuchAsync()
    {
        using var limiter = new HandshakeLimiter(Limits(o => o.MaxTrackedAddresses = 1000));
        await Parallel.ForAsync(0, 20000, new ParallelOptions { MaxDegreeOfParallelism = 8 }, (i, _) =>
        {
            limiter.TryTake(IPAddress.Parse($"10.{i / 65536 % 256}.{i / 256 % 256}.{i % 256}"), 0.1);
            return ValueTask.CompletedTask;
        });
        limiter.Tracked.Should().BeLessThan(1000 + 64, "a few racing adds may pass the ceiling, never a flood");
    }
}
