#pragma warning disable CA2000 // tests: the clients live as long as the test
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using QuantumCore.Game.Persistence;
using QuantumCore.Game.Persistence.Entities;
using QuantumCore.Game.Services;
using QuantumCore;
using QuantumCore.API;
using QuantumCore.API.Game.Types;
using QuantumCore.Auth.Email;
using QuantumCore.Auth.Packets;
using QuantumCore.Auth.Persistence;
using QuantumCore.Auth.Persistence.Entities;
using QuantumCore.Cache;
using QuantumCore.Core.Networking;
using QuantumCore.Core.Packets;
using QuantumCore.HeadlessClient;
using Xunit;
using Client = QuantumCore.HeadlessClient.HeadlessClient;

namespace E2E;

/// <summary>ADR-007, the account of the player: whoever holds only the site credential cannot take an account over; the login server asks for the proof</summary>
public sealed partial class ManagementAccountsTests : IDisposable
{
    private const string Site = "site-credential-0123456789abcdefghijk";
    private const string Read = "read-credential-0123456789abcdefghijk";
    private const string Command = "command-credential-0123456789abcdefghij";
    private const string Old = "palavra-passe1", New = "nova-palavra-2";

    private readonly string _mail = Path.Combine(Path.GetTempPath(), "qcx-mail-" + Guid.NewGuid().ToString("N"));
    private int _port, _next;

    public void Dispose()
    {
        if (Directory.Exists(_mail)) Directory.Delete(_mail, true);
    }

    [GeneratedRegex(@"\b\d{8}\b")]
    private static partial Regex CodeRule();

    private async Task<TestServer> StartAsync(bool email = true, Action<string, HostingOptions>? hosting = null, Action<IServiceCollection>? replace = null)
    {
        var config = new Dictionary<string, string?>
        {
            ["Management:Address"] = "http://127.0.0.1:0", // the system gives a free port when it binds
            ["Management:Credentials:Site"] = Site,
            ["Management:Credentials:Read"] = Read,
            ["Management:Credentials:Command"] = Command,
        };
        if (email) config["Email:Folder"] = _mail;
        var server = new TestServer
        {
            Configuration = config,
            ReplaceServices = replace ?? (_ => { }),
            Hosting = (mode, o) =>
            {
                if (mode == HostingOptions.MODE_AUTH) o.MaxLoginFailuresPerIp = 10_000;
                hosting?.Invoke(mode, o);
            },
        };
        await server.InitializeAsync();
        _port = server.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>().OfType<QuantumCore.Management.ManagementServer>().Single().Port!.Value;
        return server;
    }

    private HttpClient Http(string credential)
    {
        var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{_port}") };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", credential);
        return http;
    }

    private string Address() => "192.0.2." + ++_next;

    private static async Task<string> ResultAsync(HttpResponseMessage response, CancellationToken ct) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("result").GetString()!;

    private async Task<string> RegisterAsync(HttpClient site, string name, string email, string password, CancellationToken ct, string? language = null) =>
        await ResultAsync(await site.PostAsJsonAsync("/management/v1/accounts", new { userName = name, email, password, playerAddress = Address(), language }, ct), ct);

    /// <summary>The nth email sent to this address (the worker writes them to a folder), waiting for it</summary>
    private async Task<string> MailAsync(string to, int nth, CancellationToken ct)
    {
        for (var i = 0; i < 100; i++)
        {
            var mails = Directory.Exists(_mail)
                ? Directory.GetFiles(_mail).Order().Select(File.ReadAllText).Where(t => t.StartsWith("To: " + to + "\n", StringComparison.Ordinal)).ToList() : [];
            if (mails.Count >= nth) return mails[nth - 1];
            await Task.Delay(100, ct);
        }

        throw new TimeoutException("no email for " + to);
    }

    private int Mails(string to) => Directory.Exists(_mail)
        ? Directory.GetFiles(_mail).Select(File.ReadAllText).Count(t => t.StartsWith("To: " + to + "\n", StringComparison.Ordinal)) : 0;

    private static string Code(string mail) => CodeRule().Match(mail).Value;

    private static async Task<string> LoginAsync(TestServer server, string name, string password, CancellationToken ct)
    {
        await using var auth = await PacketConnection.ConnectAsync("auth", server.Auth, Client.GetPacketReader(HostingOptions.MODE_AUTH),
            (_, _, _) => { }, Client.DefaultTimeout, ct);
        await auth.WaitForAsync<GcPhase>(p => p.Phase == EPhase.AUTH, Client.DefaultTimeout, ct);
        await auth.SendAsync(new LoginRequest { Username = name, Password = password, EncryptKey = new uint[4] }, ct);
        var reply = await auth.WaitForAsync<object>(p => p is LoginSuccess or LoginFailed, Client.DefaultTimeout, ct);
        return reply is LoginFailed failed ? failed.Status : "OK";
    }

    private static async Task<Guid> AccountIdAsync(TestServer server, string name)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<IAccountManager>().FindByNameAsync(name))!.Id;
    }

    [Fact]
    public async Task ANewAccount_ConfirmsItsEmailWithACodeSentByTheLoginServer_AndOnlyThenEntersTheGameAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        using var site = Http(Site);
        (await RegisterAsync(site, "novato", "novato@exemplo.pt", Old, ct, "pt")).Should().Be("created");
        (await RegisterAsync(site, "NOVATO", "outro@exemplo.pt", Old, ct)).Should().Be("name-taken");
        (await RegisterAsync(site, "outro", "Novato@Exemplo.pt", Old, ct)).Should().Be("email-taken");
        (await RegisterAsync(site, "curta", "c@exemplo.pt", "curta", ct)).Should().Be("refused");
        (await RegisterAsync(site, "semarroba", "sem-arroba", Old, ct)).Should().Be("refused");

        var id = await AccountIdAsync(server, "novato");
        (await LoginAsync(server, "novato", Old, ct)).Should().Be("BLOCK"); // identifies itself, does not enter
        var mail = await MailAsync("novato@exemplo.pt", 1, ct);
        mail.Should().Contain("c\u00f3digo de confirma\u00e7\u00e3o"); // PT-PT, as asked
        // with only the site credential there is nothing to confirm with: a wrong code, then the right one
        (await ResultAsync(await site.PostAsJsonAsync($"/management/v1/accounts/mine/{id}/email/confirm", new { code = "00000000", playerAddress = Address() }, ct), ct)).Should().Be("invalid-code");
        (await LoginAsync(server, "novato", Old, ct)).Should().Be("BLOCK");
        (await ResultAsync(await site.PostAsJsonAsync($"/management/v1/accounts/mine/{id}/email/confirm", new { code = Code(mail), playerAddress = Address() }, ct), ct)).Should().Be("confirmed");
        (await ResultAsync(await site.PostAsJsonAsync($"/management/v1/accounts/mine/{id}/email/confirm", new { code = Code(mail), playerAddress = Address() }, ct), ct)).Should().Be("invalid-code"); // once
        (await LoginAsync(server, "novato", Old, ct)).Should().Be("OK");

        // an unconfirmed account that is over 24 hours old frees its name and email
        (await RegisterAsync(site, "velho", "velho@exemplo.pt", Old, ct)).Should().Be("created");
        (await RegisterAsync(site, "vivo", "vivo@exemplo.pt", Old, ct)).Should().Be("created");
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var auth = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
            await auth.Accounts.Where(a => a.Username == "velho" || a.Username == "vivo").ExecuteUpdateAsync(s => s.SetProperty(a => a.CreatedAt, DateTime.UtcNow.AddHours(-25)), ct);
            var velho = await auth.Accounts.Where(a => a.Username == "velho").Select(a => a.Id).SingleAsync(ct);
            await auth.AccountCodes.Where(c => c.AccountId == velho).ExecuteUpdateAsync(s => s.SetProperty(c => c.ExpiresAt, DateTime.UtcNow.AddMinutes(-1)), ct);
        }

        (await RegisterAsync(site, "vivo", "vivo@exemplo.pt", Old, ct)).Should().Be("name-taken"); // its code can still be used: not freed
        (await RegisterAsync(site, "velho", "velho@exemplo.pt", Old, ct)).Should().Be("created");
        (await site.GetStringAsync($"/management/v1/accounts/mine/{id}", ct)).Should().Contain("no***@exemplo.pt").And.NotContain("novato@exemplo.pt").And.NotContain("$2");
    }

    [Fact]
    public async Task ChangingThePassword_NeedsTheOldOne_CountsFailuresLikeTheLogin_ClosesSessions_AndTellsTheOwnerAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync(hosting: (mode, o) =>
        {
            if (mode == HostingOptions.MODE_AUTH) o.MaxLoginFailuresPerAccount = 3;
        });
        using var site = Http(Site);
        await server.CreateAccountAsync("mudar");
        var id = await AccountIdAsync(server, "mudar");
        var shared = server.Services.GetRequiredService<ICacheManager>().Shared;
        async Task<string> ChangeAsync(string old, string next, string language = "en") => await ResultAsync(await site.PutAsJsonAsync(
            $"/management/v1/accounts/mine/{id}/password", new { oldPassword = old, newPassword = next, playerAddress = Address(), language }, ct), ct);

        (await ChangeAsync("not-the-password", New)).Should().Be("wrong-password");
        (await LoginAsync(server, "mudar", TestServer.Password, ct)).Should().Be("OK"); // nothing changed
        await shared.DelAsync($"account:token:{id}");
        for (var i = 0; i < 3; i++) await ChangeAsync("not-the-password", New);
        (await ChangeAsync(TestServer.Password, New)).Should().Be("too-many-attempts"); // the login's own counter, shared with the site
        await shared.DelAsync(LoginFailures.AccountKey(id));

        var dropped = new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sub = shared.Subscribe();
        sub.Register<Guid>("account:drop-connection", g => dropped.TrySetResult(g));
        sub.Listen();
        await shared.SetAsync($"account:token:{id}", "x");
        (await ChangeAsync(TestServer.Password, New, "pt")).Should().Be("changed");
        (await dropped.Task.WaitAsync(TimeSpan.FromSeconds(10), ct)).Should().Be(id); // the open sessions are closed
        (await shared.ExistsAsync($"account:token:{id}")).Should().Be(0);
        (await LoginAsync(server, "mudar", TestServer.Password, ct)).Should().Be("WRONGPWD");
        (await LoginAsync(server, "mudar", New, ct)).Should().Be("OK");
        // the owner is told, in the language asked, and the change is recorded in the database
        var mail = await MailAsync("mudar@e2e.test", 1, ct);
        mail.Should().Contain("mudou").And.NotContain(New);
        await using var scope = server.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<AuthDbContext>().AccountEvents.AnyAsync(e => e.AccountId == id && e.Kind == "password-changed", ct)).Should().BeTrue();
    }

    [Fact]
    public async Task AForgottenPassword_GetsACodeByEmailOnly_TheAnswerIsTheSameForEveryone_AndTheCodeServesOnceAndGivesUpAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        using var site = Http(Site);
        await server.CreateAccountAsync("esqueci");
        var id = await AccountIdAsync(server, "esqueci");
        async Task<string> ForgotAsync(string who) => await ResultAsync(await site.PostAsJsonAsync("/management/v1/accounts/forgot-password",
            new { identifier = who, playerAddress = Address(), language = "en" }, ct), ct);
        async Task<string> ResetAsync(string who, string code, string? from = null) => await ResultAsync(await site.PostAsJsonAsync("/management/v1/accounts/reset-password",
            new { identifier = who, code, newPassword = New, playerAddress = from ?? Address(), language = "en" }, ct), ct);

        // found or not (by name or by email), the site gets the same word, and only the owner's email gets a code
        (await ForgotAsync("nao-existe")).Should().Be("accepted");
        (await ForgotAsync("esqueci@e2e.test")).Should().Be("accepted");
        var mail = await MailAsync("esqueci@e2e.test", 1, ct);
        Mails("nao-existe").Should().Be(0);
        (await ResetAsync("esqueci", "00000000")).Should().Be("invalid-code");
        (await ResetAsync("nao-existe", Code(mail))).Should().Be("invalid-code"); // the same word for an account that is not there
        (await LoginAsync(server, "esqueci", TestServer.Password, ct)).Should().Be("OK"); // nothing changed
        (await ResetAsync("esqueci", Code(mail))).Should().Be("changed");
        (await ResetAsync("esqueci", Code(mail))).Should().Be("invalid-code"); // once
        (await LoginAsync(server, "esqueci", New, ct)).Should().Be("OK");

        // a few tries and the code is dead, even the right one
        (await ForgotAsync("esqueci")).Should().Be("accepted");
        var second = await MailAsync("esqueci@e2e.test", 3, ct); // the 2nd is the notice of the change
        var thief = Address(); // the tries count per account AND address: a stranger spends his own
        for (var i = 0; i < 12; i++) await ResetAsync("esqueci", "111111" + (10 + i), thief); // more than any cap of one address
        (await ResetAsync("esqueci", Code(second), thief)).Should().Be("too-many-attempts");
        var accountId = (await (await site.PostAsJsonAsync("/management/v1/accounts/reset-password", new { identifier = "esqueci", code = Code(second), newPassword = New, playerAddress = Address() }, ct)).Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("accountId").GetGuid();
        accountId.Should().Be(id); // the owner, from another address, still has the code
        second.Should().Contain("esqueci"); // the recovery email says the user name

        // a short life
        (await ForgotAsync("esqueci")).Should().Be("accepted");
        var third = await MailAsync("esqueci@e2e.test", 5, ct); // 4 is the notice of the second change
        await using (var scope = server.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<AuthDbContext>().AccountCodes.Where(c => c.AccountId == id && c.UsedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.ExpiresAt, DateTime.UtcNow.AddMinutes(-1)), ct);
        (await ResetAsync("esqueci", Code(third))).Should().Be("invalid-code");
        // nothing readable stays in the database: only a hash
        await using var read = server.Services.CreateAsyncScope();
        (await read.ServiceProvider.GetRequiredService<AuthDbContext>().AccountCodes.AnyAsync(c => c.CodeHash.Contains(Code(third)), ct)).Should().BeFalse();
    }

    [Fact]
    public async Task PasswordRecovery_NeedsThePlayersAddress_AndTheWaitingRequestsHaveALimitAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        using var site = Http(Site);
        (await site.PostAsJsonAsync("/management/v1/accounts/forgot-password", new { identifier = "alguem" }, ct)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await site.PostAsJsonAsync("/management/v1/accounts/reset-password", new { identifier = "alguem", code = "12345678", newPassword = New }, ct)).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
            // more than the worker takes in the seconds of this test
            for (var i = 0; i < 1500; i++) db.PasswordResetRequests.Add(new() { Id = Guid.NewGuid(), Identifier = "x" + i, Language = "", CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync(ct);
        }

        (await ResultAsync(await site.PostAsJsonAsync("/management/v1/accounts/forgot-password", new { identifier = "alguem", playerAddress = Address() }, ct), ct))
            .Should().Be("too-many-attempts");
    }

    [Fact]
    public async Task TheOutbox_SendsInTheBackground_ErasesWhatItSent_AndWithoutEmailConfigurationTheRoutesSayItAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using (var configured = await StartAsync())
        {
            using var site = Http(Site);
            (await RegisterAsync(site, "caixa", "caixa@exemplo.pt", Old, ct)).Should().Be("created");
            var mail = await MailAsync("caixa@exemplo.pt", 1, ct);
            await using var scope = configured.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
            await WaitForAsync(async () => await db.EmailOutbox.AsNoTracking().AnyAsync(x => x.SentAt != null, ct), ct);
            var row = await db.EmailOutbox.AsNoTracking().FirstAsync(ct);
            (row.Body + row.Recipient + row.Subject).Should().BeEmpty(); // neither the address nor the code stays
            mail.Should().Contain(Code(mail));
        }

        await using var bare = await StartAsync(email: false);
        using var site2 = Http(Site);
        (await RegisterAsync(site2, "semcaixa", "s@exemplo.pt", Old, ct)).Should().Be("email-unavailable");
        (await ResultAsync(await site2.PostAsJsonAsync("/management/v1/accounts/forgot-password", new { identifier = "admin", playerAddress = Address() }, ct), ct))
            .Should().Be("email-unavailable");
    }

    private static async Task WaitForAsync(Func<Task<bool>> condition, CancellationToken ct)
    {
        for (var i = 0; i < 100 && !await condition(); i++) await Task.Delay(100, ct);
    }

    [Fact]
    public async Task AnAccountWithGmPermissions_CannotBeChangedOrResetThroughTheSiteAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        using var site = Http(Site);
        var admin = Account.SeedAccountId;
        (await ResultAsync(await site.PutAsJsonAsync($"/management/v1/accounts/mine/{admin}/password",
            new { oldPassword = "admin", newPassword = New, playerAddress = Address() }, ct), ct)).Should().Be("not-allowed");
        (await ResultAsync(await site.PostAsJsonAsync("/management/v1/accounts/forgot-password", new { identifier = "admin", playerAddress = Address() }, ct), ct)).Should().Be("accepted");
        await WaitForAsync(async () =>
        {
            await using var s = server.Services.CreateAsyncScope();
            return !await s.ServiceProvider.GetRequiredService<AuthDbContext>().PasswordResetRequests.AnyAsync(ct);
        }, ct); // the worker took it
        Mails("admin@test.com").Should().Be(0); // the same answer, no code
        (await ResultAsync(await site.PostAsJsonAsync("/management/v1/accounts/reset-password",
            new { identifier = "admin", code = "12345678", newPassword = New, playerAddress = Address() }, ct), ct)).Should().Be("invalid-code");
    }

    [Fact]
    public async Task Deleting_NeedsThePassword_AndGivingUpNeedsItToo_AlsoAfterThe30DaysAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        using var site = Http(Site);
        await server.CreateAccountAsync("apagar");
        var id = await AccountIdAsync(server, "apagar");
        async Task<JsonElement> PostAsync(string path, string password) => await (await site.PostAsJsonAsync($"/management/v1/accounts/mine/{id}/{path}",
            new { password, playerAddress = Address() }, ct)).Content.ReadFromJsonAsync<JsonElement>(ct);

        (await PostAsync("deletion", "wrong-password-x")).GetProperty("result").GetString().Should().Be("wrong-password");
        (await LoginAsync(server, "apagar", TestServer.Password, ct)).Should().Be("OK"); // nothing was asked
        var shared = server.Services.GetRequiredService<ICacheManager>().Shared;
        await shared.DelAsync($"account:token:{id}");
        var first = await PostAsync("deletion", TestServer.Password);
        first.GetProperty("result").GetString().Should().Be("scheduled");
        first.GetProperty("dueUtc").GetDateTime().Should().BeCloseTo(DateTime.UtcNow.AddDays(30), TimeSpan.FromMinutes(1));
        (await PostAsync("deletion", TestServer.Password)).GetProperty("dueUtc").GetDateTime().Should().Be(first.GetProperty("dueUtc").GetDateTime());
        (await LoginAsync(server, "apagar", TestServer.Password, ct)).Should().Be("BLOCK");
        (await PostAsync("deletion/cancel", "wrong-password-x")).GetProperty("result").GetString().Should().Be("wrong-password");
        await using (var scope = server.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<AuthDbContext>().Accounts.Where(a => a.Id == id)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.DeletionDueAt, DateTime.UtcNow.AddDays(-5)), ct); // the 30 days are over
        (await PostAsync("deletion/cancel", TestServer.Password)).GetProperty("result").GetString().Should().Be("cancelled");
        (await LoginAsync(server, "apagar", TestServer.Password, ct)).Should().Be("OK");
    }

    [Fact]
    public async Task TheCaps_DoNotDependOnTheAddressTheSiteDeclaresAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        using var site = Http(Site);
        await server.CreateAccountAsync("limite");
        var id = await AccountIdAsync(server, "limite");
        string? last = null;
        // a different address every time: the account still gets only so many a hour
        for (var i = 0; i < AuthSiteAccountsModuleCaps + 1; i++)
            last = await ResultAsync(await site.PutAsJsonAsync($"/management/v1/accounts/mine/{id}/password",
                new { oldPassword = "wrong-old-password", newPassword = New, playerAddress = Address() }, ct), ct);
        last.Should().Be("too-many-attempts");
    }

    private const int AuthSiteAccountsModuleCaps = QuantumCore.Auth.AuthSiteAccountsModule.PerAccountPerHour;

    [Fact]
    public async Task WithOnlyTheSiteCredential_NoRouteChangesAnotherPersonsAccountAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        using var site = Http(Site);
        await server.CreateAccountAsync("vitima");
        var id = await AccountIdAsync(server, "vitima");
        // everything the credential can try without the owner's password or the owner's email
        await site.PutAsJsonAsync($"/management/v1/accounts/mine/{id}/password", new { oldPassword = "guess-guess-1", newPassword = New, playerAddress = Address() }, ct);
        await site.PostAsJsonAsync("/management/v1/accounts/reset-password", new { identifier = "vitima", code = "12345678", newPassword = New, playerAddress = Address() }, ct);
        await site.PostAsJsonAsync($"/management/v1/accounts/mine/{id}/deletion", new { password = "guess-guess-1", playerAddress = Address() }, ct);
        await site.PostAsJsonAsync($"/management/v1/accounts/mine/{id}/email/confirm", new { code = "12345678", playerAddress = Address() }, ct);
        (await site.PostAsJsonAsync("/management/v1/accounts/contact", new { text = "vitima" }, ct)).StatusCode.Should().Be(HttpStatusCode.NotFound); // no route that gives the email
        (await LoginAsync(server, "vitima", TestServer.Password, ct)).Should().Be("OK"); // the password is still the owner's
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        (await db.Accounts.AsNoTracking().FirstAsync(a => a.Id == id, ct)).DeletionDueAt.Should().BeNull();
    }

    [Fact]
    public async Task TheCharactersOfAnAccount_AreListedForTheStaffWithMoreAndForTheOwnerWithOnlyWhatTheSiteNeedsAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        var (bot, _) = await server.EnterGameAsync("heroi", "Heroi", ct);
        await using var botScope = bot;
        var id = await AccountIdAsync(server, "heroi");
        using var read = Http(Read);
        using var site = Http(Site);
        var staff = (await read.GetFromJsonAsync<JsonElement>($"/management/v1/accounts/{id}/characters", ct))[0];
        staff.GetProperty("name").GetString().Should().Be("Heroi");
        staff.TryGetProperty("yang", out _).Should().BeTrue();
        var own = (await site.GetFromJsonAsync<JsonElement>($"/management/v1/accounts/mine/{id}/characters", ct))[0];
        own.GetProperty("name").GetString().Should().Be("Heroi");
        own.GetProperty("kingdom").GetString().Should().NotBeNullOrEmpty();
        own.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("id", "name", "level", "class", "kingdom");
        (await site.GetFromJsonAsync<JsonElement>($"/management/v1/accounts/mine/{Guid.NewGuid()}/characters", ct)).GetArrayLength().Should().Be(0);
        (await site.GetAsync($"/management/v1/accounts/{id}/characters", ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden); // the owner's scope does not read the staff's list
    }

    [Fact]
    public async Task TheEmails_UseTheLanguageOfTheAccount_WhenTheRequestDoesNotSayAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        using var site = Http(Site);
        await server.CreateAccountAsync("lingua");
        await using (var scope = server.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<AuthDbContext>().Accounts.Where(a => a.Username == "lingua")
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.Language, "pt"), ct);
        (await ResultAsync(await site.PostAsJsonAsync("/management/v1/accounts/forgot-password", new { identifier = "lingua", playerAddress = Address() }, ct), ct)).Should().Be("accepted");
        (await MailAsync("lingua@e2e.test", 1, ct)).Should().Contain("C\u00f3digo para a nova palavra-passe");
    }

    [Fact]
    public async Task WithTheLoginApartFromTheGame_TheStaffListComesFromTheSharedCache_AndAMissingListIsUnavailableNotAllowedAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        // no direct registration: the login server only has the shared cache, as in an installation with two processes
        await using var server = await StartAsync(replace: services => services.RemoveAll<IStaffAccounts>());
        using var site = Http(Site);
        var shared = server.Services.GetRequiredService<ICacheManager>().Shared;
        var publisher = server.Services.GetServices<IHostedService>().OfType<StaffAccountsPublisher>().Single();
        await WaitForAsync(async () => await shared.ExistsAsync(IStaffAccounts.CacheKey) == 1, ct); // published at start

        var (bot, character) = await server.EnterGameAsync("comum", "Comum", ct);
        await using var botScope = bot;
        var id = await AccountIdAsync(server, "comum");
        async Task<string> ChangeAsync(Guid account, string old, string next) => await ResultAsync(await site.PutAsJsonAsync(
            $"/management/v1/accounts/mine/{account}/password", new { oldPassword = old, newPassword = next, playerAddress = Address() }, ct), ct);

        (await ChangeAsync(Account.SeedAccountId, "admin", New)).Should().Be("not-allowed"); // in the list
        (await ChangeAsync(Account.SeedAccountId, "wrong-one", New)).Should().Be("wrong-password"); // staff or not, a wrong password gets the same word
        (await ChangeAsync(id, TestServer.Password, New)).Should().Be("changed"); // not in it

        // the list is gone (the game server stopped, or it expired): everyone is refused, with a word that names the cause
        await shared.DelAsync(IStaffAccounts.CacheKey);
        (await ChangeAsync(id, New, Old)).Should().Be("unavailable");
        (await ResultAsync(await site.PostAsJsonAsync("/management/v1/accounts/forgot-password", new { identifier = "nao-existe", playerAddress = Address() }, ct), ct)).Should().Be("unavailable");
        (await ResultAsync(await site.PostAsJsonAsync("/management/v1/accounts/reset-password",
            new { identifier = "comum", code = "12345678", newPassword = Old, playerAddress = Address() }, ct), ct)).Should().Be("unavailable");

        // published again it works; a permission given meanwhile is seen at the next publication
        await publisher.PublishAsync(ct);
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GameDbContext>();
            db.PermissionUsers.Add(new PermUser { GroupId = PermGroup.OperatorGroup, PlayerId = character.Id });
            await db.SaveChangesAsync(ct);
        }

        await publisher.PublishAsync(ct);
        (await ChangeAsync(id, New, Old)).Should().Be("not-allowed");
    }

    private sealed class ScriptedSender : IEmailSender
    {
        public readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> Sent = new();

        public Task SendAsync(EmailMessage message, CancellationToken token)
        {
            if (message.To.StartsWith("b@", StringComparison.Ordinal)) throw new ArgumentException("the provider refused it"); // not an SmtpException
            Sent.AddOrUpdate(message.To, 1, (_, n) => n + 1);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task ABatchThatFailsInTheMiddle_DoesNotSendTheOthersAgain_AndWhatCannotBeSentLosesItsContentAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var sender = new ScriptedSender();
        await using var server = await StartAsync(replace: services => { services.RemoveAll<IEmailSender>(); services.AddSingleton<IEmailSender>(sender); });
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
            var now = DateTime.UtcNow;
            foreach (var (to, expires) in new (string, DateTime?)[] { ("a@exemplo.pt", null), ("b@exemplo.pt", null), ("c@exemplo.pt", null), ("d@exemplo.pt", now.AddMinutes(-5)), ("not an address", null) })
                db.EmailOutbox.Add(new EmailOutboxEntry { Id = Guid.NewGuid(), Recipient = to, Subject = "s", Body = "code 12345678", CreatedAt = now.AddMinutes(-10), NextAttemptAt = now.AddMinutes(-1), ExpiresAt = expires });
            await db.SaveChangesAsync(ct);
        }

        await WaitForAsync(() => Task.FromResult(sender.Sent.ContainsKey("a@exemplo.pt") && sender.Sent.ContainsKey("c@exemplo.pt")), ct);
        await Task.Delay(5000, ct); // two more rounds of the worker
        sender.Sent["a@exemplo.pt"].Should().Be(1);
        sender.Sent["c@exemplo.pt"].Should().Be(1);
        sender.Sent.Keys.Should().BeEquivalentTo("a@exemplo.pt", "c@exemplo.pt"); // not the failing one, not the dead code, not the text that is no address
        await using var read = server.Services.CreateAsyncScope();
        var rows = await read.ServiceProvider.GetRequiredService<AuthDbContext>().EmailOutbox.AsNoTracking().ToListAsync(ct);
        rows.Should().HaveCount(5);
        rows.Count(r => r.SentAt != null).Should().Be(2);
        rows.Single(r => r.Attempts == 1).Recipient.Should().Be("b@exemplo.pt"); // tried again later, not at once
        rows.Where(r => r.SentAt == null && r.Attempts == 8).Should().HaveCount(2).And.OnlyContain(r => r.Body == "" && r.Recipient == "" && r.Subject == "");
    }

    [Fact]
    public async Task AnAccountMadeInTheGame_WithAnEmailThatIsNoAddress_ChangesItsPassword_AndTheOtherMailsStillGoOutAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        using var site = Http(Site);
        await server.CreateAccountAsync("antigo");
        var id = await AccountIdAsync(server, "antigo");
        await using (var scope = server.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<AuthDbContext>().Accounts.Where(a => a.Id == id)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.Email, "Jo\u00e3o <joao@x>"), ct);
        (await ResultAsync(await site.PutAsJsonAsync($"/management/v1/accounts/mine/{id}/password",
            new { oldPassword = TestServer.Password, newPassword = New, playerAddress = Address() }, ct), ct)).Should().Be("changed");
        (await RegisterAsync(site, "recente", "recente@exemplo.pt", Old, ct)).Should().Be("created");
        (await MailAsync("recente@exemplo.pt", 1, ct)).Should().Contain("To: recente@exemplo.pt");
        Directory.GetFiles(_mail).Select(File.ReadAllText).Should().NotContain(t => t.Contains("Jo\u00e3o", StringComparison.Ordinal));
        (await LoginAsync(server, "antigo", New, ct)).Should().Be("OK");
        // a name that is no address is also refused when it is asked in the registration
        (await RegisterAsync(site, "estranho", "Jo\u00e3o <joao@x.pt>", Old, ct)).Should().Be("refused");
    }

    [Fact]
    public async Task AskingForAForgottenPassword_StoresTheSameThingForKnownAndUnknownNames_AndDoesTheRestAfterTheAnswerAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync(replace: services => services.Remove(services.Single(x => x.ServiceType == typeof(IHostedService) && x.ImplementationType == typeof(EmailOutboxWorker))));
        using var site = Http(Site);
        await server.CreateAccountAsync("conhecido");
        foreach (var who in new[] { "conhecido", "desconhecido" })
            (await ResultAsync(await site.PostAsJsonAsync("/management/v1/accounts/forgot-password", new { identifier = who, playerAddress = Address(), language = "pt" }, ct), ct)).Should().Be("accepted");
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        var requests = await db.PasswordResetRequests.AsNoTracking().OrderBy(x => x.Identifier).ToListAsync(ct);
        requests.Select(r => (r.Language, r.CreatedAt.Kind)).Distinct().Should().HaveCount(1); // one shape
        requests.Select(r => r.Identifier).Should().Equal("conhecido", "desconhecido");
        // nothing else happened inside the request: no code, no email, no event
        (await db.AccountCodes.CountAsync(ct)).Should().Be(0);
        (await db.EmailOutbox.CountAsync(ct)).Should().Be(0);
        (await db.AccountEvents.CountAsync(e => e.Kind == "reset-requested", ct)).Should().Be(0);
    }
}
