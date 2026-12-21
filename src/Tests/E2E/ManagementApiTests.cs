#pragma warning disable CA2000 // tests: the clients live as long as the test
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AwesomeAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using QuantumCore;
using QuantumCore.Management;
using Xunit;

namespace E2E;

/// <summary>ADR-007, first part: the internal HTTP of the process over the real server, with the three credentials</summary>
public sealed class ManagementApiTests
{
    private const string Site = "site-credential-0123456789abcdefghijk";
    private const string Read = "read-credential-0123456789abcdefghijk";
    private const string Command = "command-credential-0123456789abcdefghij";

    private static Dictionary<string, string?> Config(int port) => new()
    {
        ["Management:Address"] = $"http://127.0.0.1:{port}",
        ["Management:Credentials:Site"] = Site,
        ["Management:Credentials:Read"] = Read,
        ["Management:Credentials:Command"] = Command,
    };

    // Config(0): the system gives a free port when it binds, so no other test class can take it first
    private static int Port(TestServer server) =>
        server.Services.GetServices<IHostedService>().OfType<ManagementServer>().Single().Port!.Value;

    private static HttpClient Client(int port, string? credential)
    {
        var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
        if (credential is not null) http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", credential);
        return http;
    }

    private static async Task<(TestServer Server, int Port)> StartAsync(Action<string, HostingOptions>? hosting = null)
    {
        var server = new TestServer { Configuration = Config(0), Hosting = hosting ?? ((_, _) => { }) };
        await server.InitializeAsync();
        return (server, Port(server));
    }

    [Fact]
    public async Task WithoutAnAddress_TheApiIsOff_AndNothingListensAsync()
    {
        await using var server = new TestServer();
        await server.InitializeAsync();
        server.Services.GetServices<IHostedService>().OfType<ManagementServer>().Single().Port.Should().BeNull();
    }

    [Fact]
    public async Task EachCredential_OpensOnlyItsOwnScope_AndNoCredentialOpensNothingAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (server, port) = await StartAsync();
        await using var _ = server;
        using var none = Client(port, null);
        using var wrong = Client(port, "wrong-credential-0123456789abcdefghijkl");
        using var site = Client(port, Site);
        using var read = Client(port, Read);
        using var command = Client(port, Command);

        (await none.GetAsync("/management/v1/status", ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await wrong.GetAsync("/management/v1/status", ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await site.GetAsync("/management/v1/status", ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await site.GetAsync("/management/v1/health", ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await read.GetAsync("/management/v1/status", ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await read.GetAsync("/management/v1/health", ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await command.GetAsync("/management/v1/health", ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await read.GetAsync("/management/v1/nao-existe", ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Status_CountsThePlayersInTheGame_AndHealthReportsTheTickAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (server, port) = await StartAsync();
        await using var _ = server;
        var (bot, _) = await server.EnterGameAsync("gestao1", "Gestao1", ct);
        await using var __ = bot;
        using var site = Client(port, Site);
        using var read = Client(port, Read);

        // the tick publishes the players about once a second
        await TestServer.WaitUntilAsync(async () =>
            (await site.GetFromJsonAsync<JsonElement>("/management/v1/status", ct)).GetProperty("playersOnline").GetInt32() == 1,
            "the tick published the player", ct);
        var status = await site.GetFromJsonAsync<JsonElement>("/management/v1/status", ct);
        status.GetProperty("channels")[0].GetProperty("players").GetInt32().Should().Be(1);

        await TestServer.WaitUntilAsync(async () =>
            (await read.GetFromJsonAsync<JsonElement>("/management/v1/health", ct)).GetProperty("tickP99Ms").ValueKind == JsonValueKind.Number,
            "the first ticks were measured", ct);
        var health = await read.GetFromJsonAsync<JsonElement>("/management/v1/health", ct);
        health.GetProperty("tickLimitMs").GetDouble().Should().Be(1000.0 / new QuantumCore.Game.Extensions.GameOptions().TickRate);
        health.GetProperty("writeQueueLength").GetInt64().Should().BeGreaterThanOrEqualTo(0);
    }

    [Fact]
    public async Task TheCharacterSheet_ListsTheItems_AndNeverTheHashOrTheDeleteCodeAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (server, port) = await StartAsync();
        await using var _ = server;
        var (bot, _) = await server.EnterGameAsync("gestao2", "Gestao2", ct);
        await using var __ = bot;
        var player = server.Player("Gestao2");
        await server.GiveItemAsync(player, TestServer.Sword);
        using var read = Client(port, Read);

        await TestServer.WaitUntilAsync(async () =>
            (await read.GetFromJsonAsync<JsonElement>($"/management/v1/characters/{player.Player.Id}", ct)).GetProperty("online").GetBoolean(),
            "the tick published the player", ct);
        var text = await read.GetStringAsync($"/management/v1/characters/{player.Player.Id}", ct);
        var sheet = JsonDocument.Parse(text).RootElement;
        sheet.GetProperty("name").GetString().Should().Be("Gestao2");
        sheet.GetProperty("online").GetBoolean().Should().BeTrue();
        sheet.GetProperty("source").GetString().Should().Be("database"); // read from the database, seconds behind the game
        sheet.GetProperty("readAtUtc").GetDateTime().Should().BeAfter(DateTime.UtcNow.AddMinutes(-1));
        sheet.GetProperty("items").EnumerateArray().Should().Contain(i => i.GetProperty("vnum").GetUInt32() == TestServer.Sword);
        text.Should().NotContainEquivalentOf("password").And.NotContainEquivalentOf("deleteCode").And.NotContain("$2");
        (await read.GetAsync("/management/v1/characters/4000000", ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task ABodyOverTheLimit_IsRefused_BeforeTheHandlerAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (server, port) = await StartAsync();
        await using var _ = server;
        using var site = Client(port, Site);
        var huge = new StringContent(new string('a', 200_000), System.Text.Encoding.UTF8, "application/json");
        var response = await site.PostAsync("/management/v1/accounts/verify", huge, ct);
        ((int)response.StatusCode).Should().BeOneOf(400, 413);
    }

    [Fact]
    public async Task VerifyingAPassword_UsesTheLoginCounters_PerAccount_AndAnswersTheSameForAnUnknownNameAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (server, port) = await StartAsync((mode, o) =>
        {
            if (mode == HostingOptions.MODE_AUTH) o.MaxLoginFailuresPerAccount = 3;
        });
        await using var _ = server;
        await server.CreateAccountAsync("gestao3");
        using var site = Client(port, Site);
        using var read = Client(port, Read);

        async Task<string> VerifyAsync(string name, string password, string address = "203.0.113.5")
        {
            var response = await site.PostAsJsonAsync("/management/v1/accounts/verify", new { userName = name, password, playerAddress = address }, ct);
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            return (await response.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("outcome").GetString()!;
        }

        (await VerifyAsync("gestao3", TestServer.Password)).Should().Be("ok");
        (await VerifyAsync("nobody-here", "whatever")).Should().Be("wrong");
        for (var i = 0; i < 3; i++) (await VerifyAsync("gestao3", "wrong-" + i, "203.0.113." + (10 + i))).Should().Be("wrong");
        // locked for the account now, even with the right password and from a new address
        (await VerifyAsync("gestao3", TestServer.Password, "198.51.100.77")).Should().Be("too-many-attempts");

        // a name without an account gets the same answers, in the same order
        for (var i = 0; i < 2; i++) (await VerifyAsync("nobody-here", "wrong-" + i, "203.0.113." + (30 + i))).Should().Be("wrong");
        (await VerifyAsync("nobody-here", "whatever", "198.51.100.78")).Should().Be("too-many-attempts");
        foreach (var bad in new[] { "127.0.0.1", "::1", "::ffff:127.0.0.1", "0.0.0.0", "1", "010.0.0.1" })
        {
            (await site.PostAsJsonAsync("/management/v1/accounts/verify", new { userName = "x", password = "y", playerAddress = bad }, ct))
                .StatusCode.Should().Be(HttpStatusCode.BadRequest, bad);
        }

        // the read credential cannot ask the site's question
        (await read.PostAsJsonAsync("/management/v1/accounts/verify", new { userName = "x", password = "y" }, ct)).StatusCode
            .Should().Be(HttpStatusCode.Forbidden);
        // an invalid address and an unknown member are refused
        (await site.PostAsJsonAsync("/management/v1/accounts/verify", new { userName = "x", password = "y", playerAddress = "not-an-ip" }, ct)).StatusCode
            .Should().Be(HttpStatusCode.BadRequest);
        (await site.PostAsJsonAsync("/management/v1/accounts/verify", new { userName = "x", password = "y", extra = 1 }, ct)).StatusCode
            .Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task TheAccountReads_MaskTheEmail_NeverTakeOneInTheSearch_AndFindOneByTheBodyAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (server, port) = await StartAsync();
        await using var _ = server;
        await server.CreateAccountAsync("gestao4");
        using var read = Client(port, Read);

        (await read.GetAsync("/management/v1/players?text=gestao4%40e2e.test", ct)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var page = await read.GetFromJsonAsync<JsonElement>("/management/v1/players?text=gestao4", ct);
        page.GetProperty("total").GetInt32().Should().Be(1);
        var id = page.GetProperty("hits")[0].GetProperty("accountId").GetGuid();

        var found = await (await read.PostAsJsonAsync("/management/v1/accounts/find-by-email", new { email = "GESTAO4@e2e.test" }, ct))
            .Content.ReadFromJsonAsync<JsonElement>(ct);
        found.GetProperty("accountId").GetGuid().Should().Be(id);

        var text = await read.GetStringAsync($"/management/v1/accounts/{id}", ct);
        text.Should().Contain("ge***@e2e.test").And.NotContain("gestao4@e2e.test").And.NotContainEquivalentOf("password");
        (await read.GetAsync($"/management/v1/accounts/{Guid.NewGuid()}", ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await read.GetFromJsonAsync<JsonElement>($"/management/v1/accounts/{id}/sanctions", ct)).GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task TheGmLog_PagesBy_TimeAndId_SoEntriesOfTheSameInstantAreNotLostAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (server, port) = await StartAsync();
        await using var _ = server;
        var at = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<QuantumCore.Game.Persistence.GameDbContext>();
            for (var i = 0; i < 5; i++)
                db.GmCommandLog.Add(new QuantumCore.Game.Persistence.Entities.GmCommandLogEntry { OccurredAt = at, PlayerName = "gm", Command = "c" + i, Arguments = "" });
            await db.SaveChangesAsync(ct);
        }

        using var read = Client(port, Read);
        var seen = new List<string>();
        string query = "?max=2";
        for (var page = 0; page < 5; page++)
        {
            var rows = await read.GetFromJsonAsync<JsonElement>("/management/v1/gm-commands" + query, ct);
            if (rows.GetArrayLength() == 0) break;
            seen.AddRange(rows.EnumerateArray().Select(r => r.GetProperty("command").GetString()!));
            var last = rows[rows.GetArrayLength() - 1];
            query = $"?max=2&before={Uri.EscapeDataString(last.GetProperty("atUtc").GetDateTime().ToString("O"))}&before-id={last.GetProperty("id").GetInt64()}";
        }

        seen.Should().BeEquivalentTo(["c0", "c1", "c2", "c3", "c4"]).And.OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task TheRateLimit_IsPerScope_AndTheSiteHasMoreByDefaultAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var config = Config(0);
        config["Management:RequestsPerMinute:Read"] = "3";
        await using var server = new TestServer { Configuration = config };
        await server.InitializeAsync();
        var port = Port(server);
        using var read = Client(port, Read);
        using var site = Client(port, Site);
        for (var i = 0; i < 3; i++) (await read.GetAsync("/management/v1/health", ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await read.GetAsync("/management/v1/health", ct)).StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        (await site.GetAsync("/management/v1/status", ct)).StatusCode.Should().Be(HttpStatusCode.OK); // another scope, its own count
        var limits = ManagementOptions.Read(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Management:Address"] = "http://127.0.0.1:1" }).Build())!
            .RequestsPerMinute;
        limits[ManagementScope.Site].Should().BeGreaterThan(limits[ManagementScope.Read]);
    }

    [Fact]
    public void TheOptions_RefuseHttpOutsideLoopback_AndHttpsWithoutACertificate()
    {
        static IConfiguration Of(string address) => new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Management:Address"] = address }).Build();
        ManagementOptions.Read(Of("")).Should().BeNull();
        ManagementOptions.Read(Of("http://127.0.0.1:8480"))!.Https.Should().BeFalse();
        ManagementOptions.Read(Of("http://[::1]:8480")).Should().NotBeNull();
        var plain = () => ManagementOptions.Read(Of("http://10.0.0.5:8480"));
        plain.Should().Throw<InvalidOperationException>();
        var noCert = () => ManagementOptions.Read(Of("https://10.0.0.5:8480"));
        noCert.Should().Throw<InvalidOperationException>().WithMessage("*Certificate*");
        var name = () => ManagementOptions.Read(Of("http://example.com:8480"));
        name.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void TheCredentials_NeedTheLength_NeverRepeat_AndTwoCanBeValidAtOnceAsync()
    {
        static ManagementCredentials Of(params (string Key, string Value)[] values) => ManagementCredentials.Read(
            new ConfigurationBuilder().AddInMemoryCollection(values.ToDictionary(v => "Management:Credentials:" + v.Key, v => (string?)v.Value)).Build());
        var short1 = () => Of(("Read", "too-short"));
        short1.Should().Throw<InvalidOperationException>().Which.Message.Should().NotContain("too-short");
        var same = () => Of(("Read", Read), ("Site", Read));
        same.Should().Throw<InvalidOperationException>();

        var rotating = Of(("Read", Read), ("ReadNext", "next-read-credential-0123456789abcdef"));
        rotating.Identify("Bearer " + Read).Should().Be(ManagementScope.Read);
        rotating.Identify("Bearer next-read-credential-0123456789abcdef").Should().Be(ManagementScope.Read);
        rotating.Identify("Bearer " + Site).Should().BeNull();
        rotating.Identify("Basic " + Read).Should().BeNull();
        rotating.Identify(null).Should().BeNull();
    }
}
