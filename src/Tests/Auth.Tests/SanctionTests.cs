#pragma warning disable xUnit1051 // the service calls are short; the token only matters for the waits
using AwesomeAssertions;
using System.Net;
using Auth.Tests.Extensions;
using Core.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using QuantumCore;
using QuantumCore.API;
using QuantumCore.Auth.PacketHandlers;
using QuantumCore.Auth.Packets;
using QuantumCore.Auth.Persistence;
using QuantumCore.Auth.Persistence.Entities;
using QuantumCore.Auth.Persistence.Extensions;
using Xunit;

namespace Auth.Tests;

/// <summary>S2-50: sanctions of accounts, with the real service, the real login and a SQLite database</summary>
public sealed class SanctionTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Start = new(2030, 1, 1, 12, 0, 0, TimeSpan.Zero);
    private readonly TestClock _clock = new(Start);
    private readonly ICacheManager _cache = Substitute.For<ICacheManager>();
    private readonly string _file = $"{Guid.NewGuid()}.testdb";
    private ServiceProvider _services = null!;
    private AsyncServiceScope _scope;
    private ISanctionService _sanctions = null!;
    private static readonly Guid AccountId = Account.SeedAccountId;

    public async ValueTask InitializeAsync()
    {
        _services = new ServiceCollection()
            .AddQuantumCoreTestLogger()
            .AddSingleton<IConfiguration>(_ => new ConfigurationBuilder().Build())
            .AddSingleton<TimeProvider>(_clock)
            .AddSingleton(_cache)
            .AddAuthDatabase()
            .Configure<DatabaseOptions>(HostingOptions.MODE_AUTH, o =>
            {
                o.ConnectionString = $"Data Source={_file};";
                o.Provider = DatabaseProvider.SQLITE;
            })
            .BuildServiceProvider();
        _scope = _services.CreateAsyncScope();
        await _scope.ServiceProvider.GetRequiredService<AuthDbContext>().Database.MigrateAsync();
        _sanctions = _scope.ServiceProvider.GetRequiredService<ISanctionService>();
    }

    public async ValueTask DisposeAsync()
    {
        await _scope.DisposeAsync();
        await _services.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        File.Delete(_file);
    }

    private async Task<string?> LoginAsync(string password = "admin")
    {
        var connection = Substitute.For<IAuthConnection>();
        connection.RemoteIpAddress.Returns(IPAddress.Loopback);
        var handler = new LoginRequestHandler(_scope.ServiceProvider.GetRequiredService<IAccountRepository>(),
            NullLogger<LoginRequestHandler>.Instance, _cache, LoginRequestHandlerTests.Hosting(), _sanctions);
        await handler.ExecuteAsync(
            new AuthPacketContext<LoginRequest>(new LoginRequest { Username = "admin", Password = password },
                connection), TestContext.Current.CancellationToken);
        var failed = connection.ReceivedCalls().Select(c => c.GetArguments().SingleOrDefault()).OfType<LoginFailed>()
            .SingleOrDefault();
        return failed?.Status;
    }

    [Fact]
    public async Task ASuspendedAccount_DoesNotEnter_AndTheClientGetsTheBlockedCodeAsync()
    {
        (await LoginAsync()).Should().BeNull();
        await _sanctions.ApplyAsync(AccountId, SanctionKind.SUSPEND, "motivo secreto", "GM", Start.UtcDateTime.AddHours(1));

        (await LoginAsync()).Should().Be("BLOCK");
    }

    [Fact]
    public async Task TheReason_NeverReachesWhoDidNotProveThePasswordAsync()
    {
        await _sanctions.ApplyAsync(AccountId, SanctionKind.BAN, "motivo secreto", "GM");

        (await LoginAsync("errada")).Should().Be("WRONGPWD", "the sanction is not revealed before the password is right");
    }

    [Fact]
    public async Task AnExpiredSuspension_LetsInAsync()
    {
        await _sanctions.ApplyAsync(AccountId, SanctionKind.SUSPEND, "x", "GM", Start.UtcDateTime.AddMinutes(10));
        _clock.Advance(TimeSpan.FromMinutes(11));

        (await LoginAsync()).Should().BeNull();
    }

    [Fact]
    public async Task AtTheExactEnd_ItIsOver_AndASecondBeforeItIsNotAsync()
    {
        await _sanctions.ApplyAsync(AccountId, SanctionKind.SUSPEND, "x", "GM", Start.UtcDateTime.AddMinutes(10));

        _clock.Advance(TimeSpan.FromMinutes(10) - TimeSpan.FromSeconds(1));
        (await LoginAsync()).Should().Be("BLOCK");
        _clock.Advance(TimeSpan.FromSeconds(1));
        (await LoginAsync()).Should().BeNull();
    }

    [Fact]
    public async Task ALiftedSanction_LetsInAsync()
    {
        var ban = await _sanctions.ApplyAsync(AccountId, SanctionKind.BAN, "x", "GM");
        (await LoginAsync()).Should().Be("BLOCK");

        (await _sanctions.LiftAsync(ban.Id, "GM2", "perdoado")).Should().BeTrue();
        (await LoginAsync()).Should().BeNull();
        (await _sanctions.LiftAsync(ban.Id, "GM2")).Should().BeFalse("it was lifted already");

        var history = await _sanctions.HistoryAsync(AccountId);
        history.Should().ContainSingle().Which.RevokedBy.Should().Be("GM2", "the row is kept, with who lifted it");
    }

    [Fact]
    public async Task TwoOverlappingSanctions_BlockUntilBothAreOverAsync()
    {
        var a = await _sanctions.ApplyAsync(AccountId, SanctionKind.SUSPEND, "a", "GM", Start.UtcDateTime.AddMinutes(10));
        var b = await _sanctions.ApplyAsync(AccountId, SanctionKind.BAN, "b", "GM");

        (await _sanctions.GetLoginBlockAsync(AccountId))!.Kind.Should().Be(SanctionKind.BAN);
        await _sanctions.LiftAsync(b.Id, "GM");
        (await LoginAsync()).Should().Be("BLOCK", "the suspension is still in force");
        _clock.Advance(TimeSpan.FromMinutes(10));
        (await LoginAsync()).Should().BeNull();
        a.Id.Should().NotBe(b.Id);
    }

    [Fact]
    public async Task AMute_DoesNotKeepTheAccountFromLoggingInAsync()
    {
        await _sanctions.ApplyAsync(AccountId, SanctionKind.MUTE, "x", "GM", Start.UtcDateTime.AddMinutes(5));

        (await LoginAsync()).Should().BeNull();
        (await _sanctions.GetMuteAsync(AccountId)).Should().NotBeNull();
        _clock.Advance(TimeSpan.FromMinutes(5));
        (await _sanctions.GetMuteAsync(AccountId)).Should().BeNull();
    }

    [Fact]
    public async Task TheSession_IsDroppedOnlyAfterTheSanctionIsWrittenAsync()
    {
        var seenInTheDatabase = false;
#pragma warning disable CA2012 // NSubstitute's setup, not a use of the ValueTask
        _cache.PublishAsync("account:drop-connection", Arg.Any<object>()).Returns(_ =>
        {
            using var other = _services.CreateScope(); // another context: only what was committed shows
            seenInTheDatabase = other.ServiceProvider.GetRequiredService<AuthDbContext>().AccountSanctions
                .AsEnumerable().Any(x => x.AccountId == AccountId); // sync: inside the substitute's callback
            return ValueTask.FromResult(1L);
        });
#pragma warning restore CA2012

        await _sanctions.ApplyAsync(AccountId, SanctionKind.SUSPEND, "x", "GM");

        seenInTheDatabase.Should().BeTrue();
        await _cache.Received(1).PublishAsync("account:drop-connection", AccountId);
    }

    [Fact]
    public async Task IfTheDatabaseRefuses_NobodyIsDroppedAsync()
    {
        var act = () => _sanctions.ApplyAsync(Guid.NewGuid(), SanctionKind.BAN, "x", "GM"); // no such account

        await act.Should().ThrowAsync<DbUpdateException>();
        await _cache.DidNotReceiveWithAnyArgs().PublishAsync(default!, default!);
    }

    [Fact]
    public async Task TheSanctionsTable_IsOnlyAddedTo_AndTheAccountCannotBeDeletedWithItAsync()
    {
        await _sanctions.ApplyAsync(AccountId, SanctionKind.BAN, "x", "GM");
        var db = _scope.ServiceProvider.GetRequiredService<AuthDbContext>();

        var act = () => db.Accounts.Where(x => x.Id == AccountId).ExecuteDeleteAsync();

        await act.Should().ThrowAsync<Exception>();
        (await db.AccountSanctions.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task TheGmLog_WritesWhatWasRecorded_AndADatabaseThatRefusesStopsNothingAsync()
    {
        var log = _services.GetRequiredService<GmCommandLog>();
        log.RetryDelay = TimeSpan.Zero;
        await log.StartAsync(TestContext.Current.CancellationToken);
        log.Record(new GmCommandRecord(Start.UtcDateTime, AccountId, 1, "GM", "kick", "Fulano", "Fulano",
            GmCommandResult.EXECUTED, null));
        await log.DrainAsync(TestContext.Current.CancellationToken);

        var db = _scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        (await db.GmCommandLog.SingleAsync()).Command.Should().Be("kick");

        // a second log on a database without the table: the write fails, a warning, and the caller never notices
        await using var broken = new ServiceCollection().AddQuantumCoreTestLogger()
            .AddSingleton<IConfiguration>(_ => new ConfigurationBuilder().Build())
            .AddAuthDatabase()
            .Configure<DatabaseOptions>(HostingOptions.MODE_AUTH, o =>
            {
                o.ConnectionString = $"Data Source={Guid.NewGuid()}.testdb;";
                o.Provider = DatabaseProvider.SQLITE;
            }).BuildServiceProvider();
        var other = broken.GetRequiredService<GmCommandLog>();
        other.RetryDelay = TimeSpan.Zero;
        await other.StartAsync(TestContext.Current.CancellationToken);
        other.Record(new GmCommandRecord(Start.UtcDateTime, AccountId, 1, "GM", "kick", "", null,
            GmCommandResult.EXECUTED, null));
        await other.DrainAsync(TestContext.Current.CancellationToken);
        other.Lost.Should().Be(1);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    }

    private sealed class TestClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }
}
