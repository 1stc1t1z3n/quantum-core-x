#pragma warning disable CA2000, CA2234 // tests: servers and clients live as long as the test
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using Core.Persistence;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NSubstitute;
using QuantumCore;
using QuantumCore.API;
using QuantumCore.Auth;
using QuantumCore.Auth.Persistence;
using QuantumCore.Auth.Persistence.Entities;
using QuantumCore.Auth.Persistence.Extensions;
using Auth.Tests.Extensions;
using AwesomeAssertions;
using Xunit;

namespace Auth.Tests;

/// <summary>The calls of the game to the auth server: the delete code is checked there, and only a yes or a no comes back</summary>
public sealed class AccountServiceTests : IAsyncLifetime
{
    private const string Credential = "test-credential-0123456789abcdef";
    private static readonly Guid Account = Guid.NewGuid();
    private readonly IDeleteCodeChecker _checker = Substitute.For<IDeleteCodeChecker>();
    private readonly IAccountLanguageWriter _languages = Substitute.For<IAccountLanguageWriter>();
    private readonly List<WebApplication> _apps = [];
    private readonly string _dir = Directory.CreateTempSubdirectory("qc-account-").FullName;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        foreach (var app in _apps) await app.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, true);
    }

    private async Task<HttpClient> StartAsync(string environment, string? credential, string? remote = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
        if (credential is not null) builder.Configuration["Auth:Credential"] = credential;
        builder.Services.AddSingleton(_checker);
        builder.Services.AddSingleton(_languages);
        var app = builder.Build();
        app.Urls.Add("http://127.0.0.1:0");
        if (remote is not null)
        {
            app.Use((context, next) =>
            {
                context.Connection.RemoteIpAddress = IPAddress.Parse(remote);
                return next(context);
            });
        }

        app.MapAccountService();
        await app.StartAsync(TestContext.Current.CancellationToken);
        _apps.Add(app);
        return new HttpClient { BaseAddress = new Uri(app.Urls.First()) };
    }

    private static HttpRequestMessage Post(string body, string? credential = Credential) =>
        new(HttpMethod.Post, ServiceCredential.CheckDeleteCodePath)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
            Headers = { Authorization = credential is null ? null : new AuthenticationHeaderValue("Bearer", credential) },
        };

    private static string Body(string code) => $$"""{"accountId":"{{Account}}","code":"{{code}}"}""";

    [Fact]
    public async Task TheAccountAddress_IsNotServedAsync()
    {
        using var http = await StartAsync("Production", Credential);
        (await http.GetAsync($"/account/{Account}", TestContext.Current.CancellationToken)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task WithoutACredential_OutsideDevelopment_TheEndpointIsNotMappedAsync()
    {
        using var http = await StartAsync("Production", null);
        (await http.SendAsync(Post(Body("1234567"), null), TestContext.Current.CancellationToken)).StatusCode
            .Should().Be(HttpStatusCode.NotFound);
        await _checker.DidNotReceiveWithAnyArgs().MatchesAsync(default, null!, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task WithoutACredential_InDevelopment_ItAnswersAsync()
    {
        _checker.MatchesAsync(Account, "1234567", Arg.Any<CancellationToken>()).Returns(true);
        using var http = await StartAsync("Development", null);
        var response = await http.SendAsync(Post(Body("1234567"), null), TestContext.Current.CancellationToken);
        (await response.Content.ReadFromJsonAsync<DeleteCodeCheckResponse>(TestContext.Current.CancellationToken))!.Match.Should().BeTrue();
    }

    [Theory]
    [InlineData("10.0.0.5", HttpStatusCode.Unauthorized)]
    [InlineData("2001:db8::1", HttpStatusCode.Unauthorized)]
    [InlineData("127.0.0.1", HttpStatusCode.OK)]
    [InlineData("::1", HttpStatusCode.OK)]
    [InlineData("::ffff:127.0.0.1", HttpStatusCode.OK)]
    public async Task WithoutACredential_InDevelopment_OnlyThisMachineIsAnsweredAsync(string remote, HttpStatusCode expected)
    {
        using var http = await StartAsync("Development", null, remote);
        (await http.SendAsync(Post(Body("1234567"), null), TestContext.Current.CancellationToken)).StatusCode.Should().Be(expected);
        if (expected != HttpStatusCode.OK)
            await _checker.DidNotReceiveWithAnyArgs().MatchesAsync(default, null!, TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("another-credential-0123456789abcdef")]
    [InlineData("test-credential-0123456789abcde")]
    public async Task AMissingOrWrongCredential_IsRefused_AndNothingIsCheckedAsync(string? credential)
    {
        using var http = await StartAsync("Production", Credential);
        (await http.SendAsync(Post(Body("1234567"), credential), TestContext.Current.CancellationToken)).StatusCode
            .Should().Be(HttpStatusCode.Unauthorized);
        await _checker.DidNotReceiveWithAnyArgs().MatchesAsync(default, null!, TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheCredentialAndTheBody_GiveOnlyAYesOrANoAsync(bool match)
    {
        _checker.MatchesAsync(Account, "1234567", Arg.Any<CancellationToken>()).Returns(match);
        using var http = await StartAsync("Production", Credential);
        var response = await http.SendAsync(Post(Body("1234567")), TestContext.Current.CancellationToken);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Should().Be($$"""{"match":{{match.ToString().ToLowerInvariant()}}}""");
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("""{"accountId":"00000000-0000-0000-0000-000000000000","code":"1"}""")]
    [InlineData("""{"accountId":"nope","code":"1"}""")]
    [InlineData("""{"accountId":"11111111-1111-1111-1111-111111111111","code":null}""")]
    [InlineData("""{"accountId":"11111111-1111-1111-1111-111111111111","code":"123456789012345678901234567890123"}""")]
    public async Task AnInvalidBody_IsRefusedAsync(string body)
    {
        using var http = await StartAsync("Production", Credential);
        (await http.SendAsync(Post(body), TestContext.Current.CancellationToken)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        await _checker.DidNotReceiveWithAnyArgs().MatchesAsync(default, null!, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ABodyOverTheLimit_IsRefusedAsync()
    {
        using var http = await StartAsync("Production", Credential);
        var response = await http.SendAsync(Post(new string(' ', 5000) + Body("1")), TestContext.Current.CancellationToken);
        response.StatusCode.Should().BeOneOf(HttpStatusCode.BadRequest, HttpStatusCode.RequestEntityTooLarge);
    }

    [Fact]
    public void TheCredential_IsReadFromAFile_AndANeverTooShortOne_FailsTheStart()
    {
        var file = Path.Combine(_dir, "credential");
        File.WriteAllText(file, Credential + "\n");
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Auth:CredentialFile"] = file }).Build();
        ServiceCredential.Read(config).Should().Be(Credential);
        ServiceCredential.Read(new ConfigurationBuilder().Build()).Should().BeNull();
        var tooShort = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Auth:Credential"] = "short" }).Build();
        var read = () => ServiceCredential.Read(tooShort);
        read.Should().Throw<InvalidOperationException>().Which.Message.Should().NotContain("short");
    }

    private static HttpRequestMessage PostLanguage(string body, string? credential = Credential) =>
        new(HttpMethod.Post, ServiceCredential.AccountLanguagePath)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
            Headers = { Authorization = credential is null ? null : new AuthenticationHeaderValue("Bearer", credential) },
        };

    [Fact]
    public async Task TheLanguage_IsKeptWithTheCredentialAsync()
    {
        using var http = await StartAsync("Production", Credential);
        var response = await http.SendAsync(PostLanguage($$"""{"accountId":"{{Account}}","language":"EN"}"""),
            TestContext.Current.CancellationToken);
        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        await _languages.Received(1).SaveAsync(Account, Language.En, Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("""{"accountId":"00000000-0000-0000-0000-000000000000","language":"en"}""", HttpStatusCode.BadRequest, Credential)]
    [InlineData("""{"accountId":"df2ce2b2-e1b9-46e4-9d62-991b8b590d1b","language":"de"}""", HttpStatusCode.BadRequest, Credential)]
    [InlineData("""{"accountId":"df2ce2b2-e1b9-46e4-9d62-991b8b590d1b"}""", HttpStatusCode.BadRequest, Credential)]
    [InlineData("""{"accountId":"df2ce2b2-e1b9-46e4-9d62-991b8b590d1b","language":"en"}""", HttpStatusCode.Unauthorized, null)]
    public async Task AWrongLanguageOrNoCredential_KeepsNothingAsync(string body, HttpStatusCode expected, string? credential)
    {
        using var http = await StartAsync("Production", Credential);
        (await http.SendAsync(PostLanguage(body, credential), TestContext.Current.CancellationToken)).StatusCode
            .Should().Be(expected);
        await _languages.DidNotReceiveWithAnyArgs().SaveAsync(default, default, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task TheLanguage_IsWrittenToTheAccount_AndReadBackAsync()
    {
        var (services, _) = await DatabaseAsync(TimeProvider.System);
        await using var _ = services;
        var id = QuantumCore.Auth.Persistence.Entities.Account.SeedAccountId;
        using (var scope = services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
            (await scope.ServiceProvider.GetRequiredService<IAccountRepository>().FindByIdAsync(id))!.Language
                .Should().BeNull("an account that never chose one takes the game's default");
            await new AccountLanguageWriter(db).SaveAsync(id, Language.En, TestContext.Current.CancellationToken);
        }

        using var read = services.CreateScope();
        (await read.ServiceProvider.GetRequiredService<IAccountRepository>().FindByIdAsync(id))!.Language.Should().Be("en");
    }

    // the verifier, on a real database and the clock of the test

    private async Task<(ServiceProvider Services, string Code)> DatabaseAsync(TimeProvider clock)
    {
        var services = new ServiceCollection()
            .AddQuantumCoreTestLogger()
            .AddSingleton<IConfiguration>(_ => new ConfigurationBuilder().Build())
            .AddAuthDatabase()
            .AddSingleton(clock)
            .AddSingleton(p => new DeleteCodeAttempts(p.GetRequiredService<TimeProvider>()))
            .AddScoped<IDeleteCodeChecker, DeleteCodeVerifier>()
            .Configure<DatabaseOptions>(HostingOptions.MODE_AUTH, opts =>
            {
                opts.ConnectionString = $"Data Source={Path.Combine(_dir, "auth.db")}";
                opts.Provider = DatabaseProvider.SQLITE;
            })
            .BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        await db.Database.MigrateAsync(TestContext.Current.CancellationToken);
        var code = await db.Accounts.Where(x => x.Id == QuantumCore.Auth.Persistence.Entities.Account.SeedAccountId)
            .Select(x => x.DeleteCode).SingleAsync(TestContext.Current.CancellationToken);
        return (services, code);
    }

    private static Task<bool> CheckAsync(IServiceProvider services, Guid id, string code)
    {
        using var scope = services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<IDeleteCodeChecker>().MatchesAsync(id, code, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task TheRightCode_Matches_AWrongOne_AndAnUnknownAccount_DoNotAsync()
    {
        var (services, code) = await DatabaseAsync(TimeProvider.System);
        await using var _ = services;
        var seed = QuantumCore.Auth.Persistence.Entities.Account.SeedAccountId;
        (await CheckAsync(services, seed, code)).Should().BeTrue();
        (await CheckAsync(services, seed, code + "0")).Should().BeFalse();
        (await CheckAsync(services, Guid.NewGuid(), code)).Should().BeFalse();
    }

    [Fact]
    public async Task AfterTooManyWrongCodes_EvenTheRightOneIsRefused_UntilTheWindowPassesAsync()
    {
        var clock = new ManualClock();
        var (services, code) = await DatabaseAsync(clock);
        await using var _ = services;
        var seed = QuantumCore.Auth.Persistence.Entities.Account.SeedAccountId;
        for (var i = 0; i < DeleteCodeAttempts.MaxFailures; i++) (await CheckAsync(services, seed, "wrong" + i)).Should().BeFalse();
        (await CheckAsync(services, seed, code)).Should().BeFalse();
        clock.Advance(DeleteCodeAttempts.Window);
        (await CheckAsync(services, seed, code)).Should().BeTrue();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task AnAccountWithoutACode_NeverMatches_AndCostsNoAttemptAsync(string stored)
    {
        var (services, code) = await DatabaseAsync(TimeProvider.System);
        await using var _ = services;
        var id = Guid.NewGuid();
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
            db.Accounts.Add(new QuantumCore.Auth.Persistence.Entities.Account
            {
                Id = id, Username = "semcodigo", Password = "x", Email = "s@e2e.test", Status = 1, DeleteCode = stored,
                CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow,
            });
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        for (var i = 0; i < DeleteCodeAttempts.MaxFailures * 2; i++)
        {
            (await CheckAsync(services, id, "")).Should().BeFalse();
            (await CheckAsync(services, id, stored)).Should().BeFalse();
        }

        services.GetRequiredService<DeleteCodeAttempts>().TryBegin(id).Should().BeTrue(); // nothing was counted
        (await CheckAsync(services, QuantumCore.Auth.Persistence.Entities.Account.SeedAccountId, code)).Should().BeTrue();
    }

    [Fact]
    public void ATableAtItsCeiling_RefusesNewAccounts_UntilTheWindowPasses()
    {
        var clock = new ManualClock();
        var attempts = new DeleteCodeAttempts(clock);
        for (var i = 0; i < DeleteCodeAttempts.MaxAccounts; i++) attempts.TryBegin(Guid.NewGuid()).Should().BeTrue();
        attempts.TryBegin(Guid.NewGuid()).Should().BeFalse(); // full, nothing has expired
        clock.Advance(DeleteCodeAttempts.Window);
        attempts.TryBegin(Guid.NewGuid()).Should().BeTrue(); // the first sweep after the window frees the table
        for (var i = 0; i < DeleteCodeAttempts.MaxAccounts - 1; i++) attempts.TryBegin(Guid.NewGuid()).Should().BeTrue();
        clock.Advance(TimeSpan.FromMilliseconds(500));
        attempts.TryBegin(Guid.NewGuid()).Should().BeFalse(); // full again
    }

    [Fact]
    public async Task ARightCode_ClearsTheCountAsync()
    {
        var (services, code) = await DatabaseAsync(TimeProvider.System);
        await using var _ = services;
        var seed = QuantumCore.Auth.Persistence.Entities.Account.SeedAccountId;
        for (var round = 0; round < 3; round++)
        {
            for (var i = 0; i < DeleteCodeAttempts.MaxFailures - 1; i++) (await CheckAsync(services, seed, "wrong")).Should().BeFalse();
            (await CheckAsync(services, seed, code)).Should().BeTrue();
        }
    }

    [Fact]
    public async Task UnknownAccounts_AreNotCountedAsync()
    {
        var (services, code) = await DatabaseAsync(TimeProvider.System);
        await using var _ = services;
        for (var i = 0; i < DeleteCodeAttempts.MaxFailures * 3; i++) await CheckAsync(services, Guid.NewGuid(), "x");
        (await CheckAsync(services, QuantumCore.Auth.Persistence.Entities.Account.SeedAccountId, code)).Should().BeTrue();
    }

    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }
}
