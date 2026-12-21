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

    // own burst 10: above 5 used, an address is heavy; global 100 with a reserve of 25
    private static CipherOptions Reserve(double perSecond = 1) => Limits(o =>
        { o.GlobalBurst = 100; o.GlobalPerSecond = perSecond; o.PerIpBurst = 10; o.PerIpPerSecond = 0.001; o.ReservedFraction = 0.25; o.KnownValidity = TimeSpan.FromMinutes(5); });

    private static void UseMoreThanHalfOfItsOwn(HandshakeLimiter limiter, IPAddress address)
    {
        for (var i = 0; i < 6; i++) limiter.TryTake(address, 1).Should().BeTrue();
    }

    /// <summary>Light addresses, none with a login, take 63 of what is left (88, after two that used 6 each): the global bucket is at its reserve, 25.
    /// Light ones can take it all, so the take is counted</summary>
    private static void DrainToTheReserve(HandshakeLimiter limiter)
    {
        for (var i = 0; i < 11; i++)
        {
            var other = IPAddress.Parse($"10.20.0.{i + 1}");
            for (var n = 0; n < (i < 10 ? 6 : 3); n++) limiter.TryTake(other, 1).Should().BeTrue();
        }
    }

    [Fact]
    public void TheReserveOfTheGlobalBucket_IsForAddressesWithAFullLoginLately_WhateverTheyUsedOfTheirOwn()
    {
        var time = new FakeTimeProvider();
        using var limiter = new HandshakeLimiter(Reserve(), time);
        var known = IPAddress.Parse("203.0.113.5");
        var unknown = IPAddress.Parse("203.0.113.1");
        limiter.NoteLogin(known);
        UseMoreThanHalfOfItsOwn(limiter, known);
        UseMoreThanHalfOfItsOwn(limiter, unknown);
        DrainToTheReserve(limiter);
        // the same use of their own: the one without a login is out of the reserve, the one with it is not
        limiter.TakeFrom(unknown, 1).Should().Be(HandshakeLimiter.Take.Global);
        limiter.TakeFrom(known, 1).Should().Be(HandshakeLimiter.Take.Taken);
    }

    /// <summary>New addresses take half of the reserve and no more, so many of them do not leave out one that has played here;
    /// with no login remembered (a restart) there is nobody to keep it for</summary>
    [Theory]
    [InlineData(true, 87)] // 100 less 12.5
    [InlineData(false, 100)]
    public void NewAddresses_TakeHalfOfTheReserve_OrAllOfItWhenNobodyIsKnown(bool someoneKnown, int expected)
    {
        using var limiter = new HandshakeLimiter(Reserve(), new FakeTimeProvider());
        var known = IPAddress.Parse("203.0.113.5");
        if (someoneKnown) limiter.NoteLogin(known);
        var taken = Enumerable.Range(1, 200).Count(i => limiter.TryTake(IPAddress.Parse($"10.20.0.{i}"), 1));
        taken.Should().Be(expected);
        limiter.TryTake(known, 1).Should().Be(someoneKnown);
    }

    [Fact]
    public void ALoginIsRemembered_OnlyForTheValidity()
    {
        var time = new FakeTimeProvider();
        using var limiter = new HandshakeLimiter(Reserve(0.001), time);
        var known = IPAddress.Parse("203.0.113.5");
        limiter.NoteLogin(known);
        UseMoreThanHalfOfItsOwn(limiter, known);
        UseMoreThanHalfOfItsOwn(limiter, IPAddress.Parse("203.0.113.1")); // 12 taken, as in the other test
        DrainToTheReserve(limiter);
        time.Advance(TimeSpan.FromMinutes(4));
        limiter.TryTake(known, 1).Should().BeTrue("a login 4 minutes ago still counts");
        time.Advance(TimeSpan.FromMinutes(2));
        limiter.TakeFrom(known, 1).Should().Be(HandshakeLimiter.Take.Global, "6 minutes: the login is forgotten and the reserve is not for it");
    }

    [Fact]
    public void TheMemoryOfLogins_HasACeiling_AndForgetsTheExpiredOnesAtIt()
    {
        var time = new FakeTimeProvider();
        using var limiter = new HandshakeLimiter(Limits(o => { o.MaxKnownAddresses = 3; o.KnownValidity = TimeSpan.FromMinutes(1); }), time);
        for (var i = 1; i <= 5; i++) limiter.NoteLogin(IPAddress.Parse($"198.51.100.{i}"));
        limiter.Known.Should().Be(3, "the others are not kept");
        limiter.NoteLogin(IPAddress.Parse("198.51.100.1")); // one that is there is renewed
        limiter.Known.Should().Be(3);
        time.Advance(TimeSpan.FromMinutes(2));
        limiter.NoteLogin(IPAddress.Parse("198.51.100.9")); // the expired ones leave to make room
        limiter.Known.Should().Be(1);
    }

    [Fact]
    public async Task WhenTheGlobalLimitRefuses_TheLogHasOneWarning_NotOnePerRefusalAsync()
    {
        var log = new CountingLogger();
        using var negotiator = CipherNegotiator.Create(
            Hosting(Pem(), CipherPolicy.Optional, o => { o.GlobalBurst = 3; o.GlobalPerSecond = 0.001; o.ReservedFraction = 0.0; }),
            HostingOptions.MODE_GAME, log)!;
        var refused = 0;
        for (var i = 0; i < 40; i++)
        {
            var from = IPAddress.Parse($"192.0.2.{i + 10}"); // each address has its own bucket: only the global one is short
            if (await negotiator.NegotiateAsync(Hello(), from, CancellationToken.None) is null) refused++;
        }

        refused.Should().BeGreaterThanOrEqualTo(36, "the global bucket had 3 handshakes (the cents of the cheap part leave a rounding)");
        log.Warnings.Should().ContainSingle(w => w.Contains("global limit"));
    }

    [Fact]
    public async Task ThePointIsNotReadBeforeTheTokenIsTaken_AnAddressOutOfBudgetIsRefusedForItAsync()
    {
        var log = new CountingLogger();
        using var negotiator = CipherNegotiator.Create(
            Hosting(Pem(), CipherPolicy.Optional, o => { o.PerIpBurst = 1; o.PerIpPerSecond = 0.001; o.CheapCost = 0.5; }),
            HostingOptions.MODE_GAME, log)!;
        (await negotiator.NegotiateAsync(Hello(), Ip, CancellationToken.None)).Should().NotBeNull(); // the whole budget
        // the point is not valid, and would be refused for it: it is refused for the budget before it is read
        (await negotiator.NegotiateAsync(new CipherHello { Point = new byte[65] }, Ip, CancellationToken.None)).Should().BeNull();
        log.Warnings.Should().ContainSingle().Which.Should().Contain("over the limit of handshakes").And.NotContain("invalid request");
    }

    [Fact]
    public async Task ValidHellosAtOnceFromOneAddress_WithinItsBurst_AllGetInAsync()
    {
        var log = new CountingLogger();
        using var negotiator = CipherNegotiator.Create(Hosting(Pem(), CipherPolicy.Optional, o => { o.PerIpBurst = 10; o.PerIpPerSecond = 0.001; }), HostingOptions.MODE_GAME, log)!;
        var hellos = Enumerable.Range(0, 10).Select(_ => Hello()).ToArray();
        var results = await Task.WhenAll(hellos.Select(h => Task.Run(() => negotiator.NegotiateAsync(h, Ip, CancellationToken.None))));
        results.Should().OnlyContain(r => r != null, "ten whole tokens for ten requests, however they interleave");
        (await negotiator.NegotiateAsync(Hello(), Ip, CancellationToken.None)).Should().BeNull();
    }

    [Fact]
    public void WhatIsGivenBack_NeverGoesAboveTheBurst()
    {
        using var limiter = new HandshakeLimiter(Limits(o => { o.PerIpBurst = 4; o.GlobalBurst = 4; o.ReservedFraction = 0; }), new FakeTimeProvider());
        limiter.TryTake(Ip, 1).Should().BeTrue();
        limiter.Refund(Ip, 100);
        for (var i = 0; i < 4; i++) limiter.TryTake(Ip, 1).Should().BeTrue();
        limiter.TryTake(Ip, 1).Should().BeFalse();
    }

    private sealed class CountingLogger : Microsoft.Extensions.Logging.ILogger
    {
        public List<string> Warnings { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId,
            TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == Microsoft.Extensions.Logging.LogLevel.Warning) lock (Warnings) Warnings.Add(formatter(state, exception));
        }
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
