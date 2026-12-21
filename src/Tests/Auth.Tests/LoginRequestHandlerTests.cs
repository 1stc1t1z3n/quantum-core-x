using System.Collections.Concurrent;
using System.Net;
using AwesomeAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute;
using QuantumCore;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.Auth.PacketHandlers;
using QuantumCore.Auth.Persistence;
using QuantumCore.Auth.Packets;
using QuantumCore.Caching.InMemory;
using Xunit;

namespace Auth.Tests;

public class LoginRequestHandlerTests
{
    private const string USERNAME = "repetido";
    private const string PASSWORD = "Segredo-123";
    private const string WRONG = "Errada-456";
    private static readonly Guid AccountId = Guid.Parse("4d7c5f61-2a3b-4f0e-9c1d-6e8a7b9c0d12");
    private static readonly string AccountTokenKey = $"account:token:{AccountId}";
    private static readonly string AccountFailures = $"login:failed:account:{AccountId}";
    private static readonly IPAddress Attacker = IPAddress.Parse("198.51.100.7");
    private static readonly IPAddress Victim = IPAddress.Parse("203.0.113.9");

    private readonly InMemoryRedisStore _shared = new();
    private readonly ICacheManager _cache = Substitute.For<ICacheManager>();
    private readonly HostingOptions _limits = new();
    private readonly TextLogger _log = new();
    private readonly LoginRequestHandler _handler;

    public LoginRequestHandlerTests()
    {
        _cache.Shared.Returns(_shared);
        _cache.Server.Returns(new InMemoryRedisStore());
        var accounts = Substitute.For<IAccountRepository>();
        accounts.FindByNameAsync(USERNAME).Returns(new AccountData
        {
            Id = AccountId, Username = USERNAME, Password = BCrypt.Net.BCrypt.HashPassword(PASSWORD, 4),
            AccountStatus = new AccountStatusData { AllowLogin = true },
        });
        _handler = new LoginRequestHandler(accounts, _log, _cache, Hosting(_limits), Substitute.For<ISanctionService>());
    }

    /// <summary>The auth's options, for a handler built by hand</summary>
    internal static IOptionsMonitor<HostingOptions> Hosting(HostingOptions? options = null)
    {
        var hosting = Substitute.For<IOptionsMonitor<HostingOptions>>();
        hosting.Get(Arg.Any<string?>()).Returns(options ?? new HostingOptions());
        return hosting;
    }

    // A second login drops the session in the game, but its core deletes the account key only after the logout
    // save. The auth deleted the key itself and let the new login in at once: it loaded the database before that
    // save, or while the old session was still in the game on another core (a rollback or a dupe).
    [Fact]
    public async Task AlreadyLoggedIn_TheDropKeepsRefusing_UntilTheOldSessionEndsAsync()
    {
        await _shared.SetAsync(AccountTokenKey, 1234u); // the session in the game

        (await LoginAsync()).Should().Be("ALREADY");
        (await LoginAsync()).Should().Be("ALREADY", "the old session has not saved and ended yet");
        await _cache.Received(1).PublishAsync("account:drop-connection", AccountId);
        (await _shared.ExistsAsync(AccountTokenKey)).Should().Be(1);

        await _shared.DelAsync(AccountTokenKey); // GameConnection.EndSessionAsync, after the logout save

        (await LoginAsync()).Should().BeNull("the next login gets in");
    }

    /// <summary>A wrong password went on to the ALREADY check, and the second one dropped the player in the game</summary>
    [Fact]
    public async Task WrongPassword_ForAnAccountInTheGame_IsWrong_AndDropsNobodyAsync()
    {
        await _shared.SetAsync(AccountTokenKey, 1234u);

        (await LoginAsync(password: WRONG)).Should().Be("WRONGPWD");
        (await LoginAsync(password: WRONG)).Should().Be("WRONGPWD");

        await _cache.DidNotReceiveWithAnyArgs().PublishAsync(default!, default!);
    }

    /// <summary>SEC-10, normal bot: a wrong password, then the right one</summary>
    [Fact]
    public async Task OneWrongPassword_ThenTheRightOne_LogsInAsync()
    {
        (await LoginAsync(password: WRONG)).Should().Be("WRONGPWD");
        (await LoginAsync()).Should().BeNull();
    }

    /// <summary>SEC-10: the client reconnects for each try; a bot that keeps one connection is closed at the limit</summary>
    [Fact]
    public async Task WrongLogins_OnOneConnection_CloseItAtTheLimitAsync()
    {
        var connection = Connection(Attacker);

        for (var i = 1; i <= _limits.MaxLoginFailuresPerConnection; i++)
        {
            connection.DidNotReceiveWithAnyArgs().Close();
            (await LoginAsync(connection, password: WRONG)).Should().Be("WRONGPWD");
        }

        connection.Received(1).Close(Arg.Any<bool>());
        _limits.MaxLoginFailuresPerConnection.Should().Be(3);
    }

    /// <summary>
    /// SEC-10: past the limit an IP's logins are refused before the password is checked, the right one too, from
    /// new connections; another IP still logs into that account, and unknown accounts count as well
    /// </summary>
    [Fact]
    public async Task WrongLogins_FromOneIp_LockItsLogins_NotTheAccountsAsync()
    {
        for (var i = 0; i < _limits.MaxLoginFailuresPerIp; i++)
        {
            (await LoginAsync(Connection(Attacker), i % 2 == 0 ? USERNAME : "ninguem", WRONG))
                .Should().Be("WRONGPWD", $"failure {i + 1}");
        }

        (await LoginAsync(Connection(Attacker))).Should().Be("BLOCK", "the right password, from the locked IP");
        (await LoginAsync(Connection(Victim))).Should().BeNull("one IP alone does not lock the account");
        _log.Lines.Should().ContainSingle(l => l.Contains("Logins from 198.51.100.7 refused"));
    }

    /// <summary>
    /// Locking an account takes the failures of several IPs (30, from at least 3 at 10 each), and the owner's right
    /// password clears the count before that. Once locked, only the IPs with failures are refused on it: a clean IP
    /// still has its password checked, so the owner gets in, and a wrong guess from it makes it one of them.
    /// </summary>
    [Fact]
    public async Task LockedAccount_RefusesTheIpsWithFailures_AndLetsTheOwnerInFromACleanOneAsync()
    {
        await FailFromIpsAsync(_limits.MaxLoginFailuresPerAccount - 1, 1);
        (await LoginAsync(Connection(Victim))).Should().BeNull("one short of the limit");
        (await _shared.ExistsAsync(AccountFailures)).Should().Be(0, "the right password cleared it");
        await _shared.DelAsync(AccountTokenKey); // that session ended

        await FailFromIpsAsync(_limits.MaxLoginFailuresPerAccount, 100);
        _log.Lines.Should().ContainSingle(l => l.Contains($"Logins for {USERNAME} refused"));

        (await LoginAsync(Connection(IPAddress.Parse("192.0.2.100")))).Should().Be("BLOCK", "an IP that guessed");
        var newGuesser = IPAddress.Parse("198.51.100.50");
        (await LoginAsync(Connection(newGuesser), password: WRONG)).Should().Be("WRONGPWD", "a clean IP is checked");
        (await LoginAsync(Connection(newGuesser))).Should().Be("BLOCK", "its guess made it one that guessed");

        (await LoginAsync(Connection(Victim))).Should().BeNull("the owner, from a clean IP");
        (await _shared.ExistsAsync(AccountFailures)).Should().Be(0);
        _limits.MaxLoginFailuresPerAccount.Should().BeGreaterThan(_limits.MaxLoginFailuresPerIp * 2);
    }

    /// <summary>Without the per-IP count there is no clean IP to tell apart: a locked account refuses everyone</summary>
    [Fact]
    public async Task LockedAccount_WithoutThePerIpLimit_RefusesEveryoneAsync()
    {
        _limits.MaxLoginFailuresPerIp = 0;
        for (var i = 0; i < _limits.MaxLoginFailuresPerAccount; i++)
        {
            await LoginAsync(Connection(Attacker), password: WRONG);
        }

        (await LoginAsync(Connection(Victim))).Should().Be("BLOCK");
    }

    /// <summary>A name without an account gets the answers of one, at the same failure</summary>
    [Theory]
    [InlineData(USERNAME)]
    [InlineData("ninguem")]
    public async Task ANameWithoutAnAccount_AnswersLikeOneAsync(string name)
    {
        _limits.MaxLoginFailuresPerIp = 0;
        for (var i = 0; i < _limits.MaxLoginFailuresPerAccount; i++)
        {
            (await LoginAsync(Connection(Attacker), name, WRONG)).Should().Be("WRONGPWD", $"failure {i + 1}");
        }

        (await LoginAsync(Connection(Attacker), name, WRONG)).Should().Be("BLOCK");
    }

    /// <summary>The lock ends once <see cref="HostingOptions.LoginLockout"/> passes after the last failure</summary>
    [Fact]
    public async Task Lock_EndsAfterTheLockoutAsync()
    {
        _limits.LoginLockout = TimeSpan.FromMilliseconds(200);
        for (var i = 0; i < _limits.MaxLoginFailuresPerIp; i++)
        {
            await LoginAsync(Connection(Attacker), password: WRONG);
        }

        (await LoginAsync(Connection(Attacker))).Should().Be("BLOCK");
        await Task.Delay(400, TestContext.Current.CancellationToken);
        (await LoginAsync(Connection(Attacker))).Should().BeNull();
    }

    /// <summary>0 turns each limit off, and nothing is counted</summary>
    [Fact]
    public async Task NoLimits_NothingCountedAsync()
    {
        _limits.MaxLoginFailuresPerConnection = _limits.MaxLoginFailuresPerIp = _limits.MaxLoginFailuresPerAccount = 0;
        var connection = Connection(Attacker);
        for (var i = 0; i < 40; i++)
        {
            (await LoginAsync(connection, password: WRONG)).Should().Be("WRONGPWD");
        }

        connection.DidNotReceiveWithAnyArgs().Close();
        (await _shared.KeysAsync("login:*")).Should().BeEmpty();
        (await LoginAsync(connection)).Should().BeNull();
    }

    /// <summary>A negative limit turned it off and a lockout of 0 deleted the counter at once: refused at start</summary>
    [Fact]
    public void LoginLimits_NegativeOrNoLockout_AreInvalid()
    {
        new HostingOptions().LoginLimitsAreValid.Should().BeTrue();
        new HostingOptions { MaxLoginFailuresPerIp = -1 }.LoginLimitsAreValid.Should().BeFalse();
        new HostingOptions { MaxLoginFailuresPerAccount = -1 }.LoginLimitsAreValid.Should().BeFalse();
        new HostingOptions { MaxLoginFailuresPerConnection = -1 }.LoginLimitsAreValid.Should().BeFalse();
        new HostingOptions { LoginLockout = TimeSpan.Zero }.LoginLimitsAreValid.Should().BeFalse();
    }

    /// <summary>SEC-10: the password never reaches the log, at any level</summary>
    [Fact]
    public async Task Passwords_NeverLoggedAsync()
    {
        for (var i = 0; i <= _limits.MaxLoginFailuresPerAccount; i++)
        {
            await LoginAsync(Connection(IPAddress.Parse($"10.0.{i}.1")), password: WRONG);
        }

        await LoginAsync(Connection(Victim));

        _log.Lines.Should().NotBeEmpty().And.NotContain(l => l.Contains(WRONG) || l.Contains(PASSWORD));
    }

    /// <summary>Wrong passwords for the account, spread over IPs so that none of them locks</summary>
    private async Task FailFromIpsAsync(int failures, int firstIp)
    {
        for (var i = 0; i < failures; i++)
        {
            var ip = IPAddress.Parse($"192.0.2.{i / (_limits.MaxLoginFailuresPerIp - 1) + firstIp}");
            (await LoginAsync(Connection(ip), password: WRONG)).Should().Be("WRONGPWD", $"failure {i + 1}");
        }
    }

    private static IAuthConnection Connection(IPAddress ip)
    {
        var connection = Substitute.For<IAuthConnection>();
        connection.RemoteIpAddress.Returns(ip);
        return connection;
    }

    /// <summary>The status of the LoginFailed sent, or null for a LoginSuccess</summary>
    private async Task<string?> LoginAsync(IAuthConnection? connection = null, string username = USERNAME,
        string password = PASSWORD)
    {
        connection ??= Connection(IPAddress.Loopback);
        connection.ClearReceivedCalls();
        await _handler.ExecuteAsync(new AuthPacketContext<LoginRequest>(
            new LoginRequest { Username = username, Password = password }, connection),
            TestContext.Current.CancellationToken);
        var sent = connection.ReceivedCalls().SelectMany(c => c.GetArguments()).ToArray();
        if (sent.OfType<LoginSuccess>().Any()) return null;
        return sent.OfType<LoginFailed>().Single().Status;
    }

    /// <summary>Every log line at every level, formatted with its values</summary>
    private sealed class TextLogger : ILogger<LoginRequestHandler>
    {
        public ConcurrentQueue<string> Lines { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Lines.Enqueue(formatter(state, exception));
    }
}
