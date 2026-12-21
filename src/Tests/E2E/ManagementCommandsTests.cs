#pragma warning disable CA2000 // tests: the clients live as long as the test
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using QuantumCore;
using QuantumCore.API;
using QuantumCore.API.Game.Types;
using QuantumCore.Auth.Packets;
using QuantumCore.Auth.Persistence;
using QuantumCore.Core.Packets;
using QuantumCore.Game.Management;
using QuantumCore.Game.Persistence;
using QuantumCore.Game.Persistence.Entities;
using QuantumCore.HeadlessClient;
using QuantumCore.Management;
using Xunit;
using Client = QuantumCore.HeadlessClient.HeadlessClient;

namespace E2E;

/// <summary>ADR-007, second part: the signed commands and the account of the player, over the real server</summary>
public sealed class ManagementCommandsTests
{
    private const string Site = "site-credential-0123456789abcdefghijk";
    private const string Read = "read-credential-0123456789abcdefghijk";
    private const string Command = "command-credential-0123456789abcdefghij";

    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private int _port;

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private async Task<TestServer> StartAsync(Dictionary<string, string?>? extra = null, Action<string, HostingOptions>? hosting = null)
    {
        _port = FreePort();
        var config = new Dictionary<string, string?>
        {
            ["Management:Address"] = $"http://127.0.0.1:{_port}",
            ["Management:Credentials:Site"] = Site,
            ["Management:Credentials:Read"] = Read,
            ["Management:Credentials:Command"] = Command,
            ["Management:Commands:PublicKeys:0"] = Convert.ToBase64String(_key.ExportSubjectPublicKeyInfo()),
        };
        foreach (var (k, v) in extra ?? []) config[k] = v;
        var server = new TestServer { Configuration = config, Hosting = hosting ?? ((_, _) => { }) };
        await server.InitializeAsync();
        return server;
    }

    private HttpClient Http(string credential)
    {
        var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{_port}") };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", credential);
        return http;
    }

    private static ManagementRequest Request(ManagedCommand command, string permission, Guid? id = null, Action<Dictionary<string, object?>>? _ = null) =>
        new(id ?? Guid.NewGuid(), command, "staff-1", "Marta", permission, "motivo interno", "reino", null, DateTime.UtcNow.AddMinutes(1), 1, "hash");

    private static (byte[] Body, string Signature) Sign(ManagementRequest request, ECDsa key)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(request, ManagementJson.Strict);
        return (body, Convert.ToBase64String(CommandSignature.Sign(body, key)));
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient http, byte[] body, string? signature, CancellationToken ct)
    {
        using var content = new ByteArrayContent(body);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        using var message = new HttpRequestMessage(HttpMethod.Post, "/gestao/v1/comandos") { Content = content };
        if (signature is not null) message.Headers.Add("X-Qcx-Signature", signature);
        return await http.SendAsync(message, ct);
    }

    private async Task<(HttpStatusCode Status, JsonElement Receipt)> PostAsync(ManagementRequest request, CancellationToken ct, ECDsa? key = null)
    {
        using var http = Http(Command);
        var (body, signature) = Sign(request, key ?? _key);
        using var response = await SendAsync(http, body, signature, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        return (response.StatusCode, text.Length > 0 && text[0] == '{' ? JsonDocument.Parse(text).RootElement.Clone() : default);
    }

    private static string State(JsonElement receipt) => receipt.GetProperty("state").GetString()!;

    [Fact]
    public async Task ANotice_IsAppliedOnTheTick_AndTheSameIdDoesNotRepeatItAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        var request = Request(new SendNoticeCommand("Manutenção às 22h"), "aviso.enviar");

        var (status, receipt) = await PostAsync(request, ct);
        status.Should().Be(HttpStatusCode.OK);
        State(receipt).Should().Be("applied");

        // the same request again (with another expiry and audit line): the same receipt, no second row, no second effect
        var again = await PostAsync(request with { ExpiresAtUtc = request.ExpiresAtUtc.AddSeconds(10), AuditSeq = 99, AuditHash = "other" }, ct);
        State(again.Receipt).Should().Be("applied");
        again.Receipt.GetProperty("id").GetGuid().Should().Be(request.Id);
        await using var scope = server.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<GameDbContext>().ManagementCommands.CountAsync(ct)).Should().Be(1);

        // another content under the same id is refused and the stored receipt stays as it was
        var other = await PostAsync(request with { Command = new SendNoticeCommand("Outro texto") }, ct);
        State(other.Receipt).Should().Be("refused");
        using var read = Http(Read);
        State(await read.GetFromJsonAsync<JsonElement>($"/gestao/v1/comandos/{request.Id}", ct)).Should().Be("applied");
        (await read.GetAsync($"/gestao/v1/comandos/{Guid.NewGuid()}", ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task EveryRefusal_IsRefused_AndOnlyAValidSignatureLeavesAReceiptAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync(new() { ["Management:Commands:MaxPerHour"] = "2" });
        using var http = Http(Command);
        var notice = new SendNoticeCommand("olá");

        // no valid signature: 403 and nothing stored
        var good = Request(notice, "aviso.enviar");
        var (body, signature) = Sign(good, _key);
        (await SendAsync(http, body, null, ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await SendAsync(http, body, "not base64!", ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await SendAsync(http, body, Convert.ToBase64String(new byte[64]), ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var tampered = (byte[])body.Clone();
        tampered[^3] ^= 1;
        (await SendAsync(http, tampered, signature, ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        using (var stranger = ECDsa.Create(ECCurve.NamedCurves.nistP256))
            (await PostAsync(good, ct, stranger)).Status.Should().Be(HttpStatusCode.Forbidden);
        using (var other = ECDsa.Create(ECCurve.NamedCurves.nistP384))
            (await PostAsync(good, ct, other)).Status.Should().Be(HttpStatusCode.Forbidden);
        // signed, but not a request of ours: an unknown member, a command that is not on the list
        var extra = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(body).Replace("\"realm\"", "\"extra\":1,\"realm\"", StringComparison.Ordinal));
        (await SendAsync(http, extra, Convert.ToBase64String(CommandSignature.Sign(extra, _key)), ct)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var console = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(body).Replace("send-notice", "run-console", StringComparison.Ordinal));
        (await SendAsync(http, console, Convert.ToBase64String(CommandSignature.Sign(console, _key)), ct)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        // a body over the limit never gets to the signature
        (await SendAsync(http, new byte[ManagementOptions.MaxBodyBytes + 1], signature, ct)).StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);
        // the read credential cannot send commands, the command one cannot read
        using (var read = Http(Read)) (await SendAsync(read, body, signature, ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // signed and read, but not allowed: a receipt "refused" for each
        async Task RefusedAsync(ManagementRequest request, string because)
        {
            var (status, receipt) = await PostAsync(request, ct);
            status.Should().Be(HttpStatusCode.OK);
            State(receipt).Should().Be("refused");
            receipt.GetProperty("detail").GetString().Should().Contain(because);
        }

        await RefusedAsync(good with { Id = Guid.NewGuid(), ExpiresAtUtc = DateTime.UtcNow.AddSeconds(-1) }, "expirou");
        await RefusedAsync(good with { Id = Guid.NewGuid(), ExpiresAtUtc = DateTime.UtcNow.AddMinutes(30) }, "longa");
        await RefusedAsync(good with { Id = Guid.NewGuid(), Realm = "producao" }, "outro reino");
        await RefusedAsync(good with { Id = Guid.NewGuid(), Reason = " " }, "motivo");
        await RefusedAsync(good with { Id = Guid.NewGuid(), Reason = new string('x', 501) }, "motivo");
        await RefusedAsync(good with { Id = Guid.NewGuid(), Permission = "personagem.expulsar" }, "permissão");
        await RefusedAsync(good with { Id = Guid.NewGuid(), Command = new SendNoticeCommand(new string('a', 201)) }, "texto");
        await RefusedAsync(good with { Id = Guid.NewGuid(), Command = new SanctionAccountCommand(Guid.NewGuid(), ManagedSanctionKind.Ban, null, "x") }, "permissão");
        await RefusedAsync(good with { Id = Guid.NewGuid(), Permission = "conta.banir", Command = new SanctionAccountCommand(Guid.NewGuid(), ManagedSanctionKind.Ban,
            DateTime.UtcNow.AddDays(-1), "x") }, "futuro");

        // the limit per author and per type: two this hour, the third is refused (the refused ones above do not count)
        State((await PostAsync(good with { Id = Guid.NewGuid() }, ct)).Receipt).Should().Be("applied");
        State((await PostAsync(good with { Id = Guid.NewGuid() }, ct)).Receipt).Should().Be("applied");
        await RefusedAsync(good with { Id = Guid.NewGuid() }, "limite");
        State((await PostAsync(good with { Id = Guid.NewGuid(), AuthorId = "staff-2" }, ct)).Receipt).Should().Be("applied"); // another author
    }

    [Fact]
    public async Task ASanction_IsGivenOnce_LiftedOnlyOnItsOwnAccount_AndNeverOnStaffAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        await server.CreateAccountAsync("alvo1");
        await server.CreateAccountAsync("alvo2");
        Guid account1, account2;
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var accounts = scope.ServiceProvider.GetRequiredService<IAccountManager>();
            account1 = (await accounts.FindByNameAsync("alvo1"))!.Id;
            account2 = (await accounts.FindByNameAsync("alvo2"))!.Id;
        }

        var apply = Request(new SanctionAccountCommand(account1, ManagedSanctionKind.Suspend, DateTime.UtcNow.AddHours(1), "Uso de programa proibido"), "conta.suspender");
        State((await PostAsync(apply, ct)).Receipt).Should().Be("applied");
        State((await PostAsync(apply with { AuditSeq = 2 }, ct)).Receipt).Should().Be("applied"); // a repeat: no second sanction

        using var read = Http(Read);
        var list = await read.GetFromJsonAsync<JsonElement>($"/gestao/v1/contas/{account1}/sancoes", ct);
        list.GetArrayLength().Should().Be(1);
        list[0].GetProperty("kind").GetString().Should().Be("suspend");
        list[0].GetProperty("reason").GetString().Should().Be("Uso de programa proibido"); // what the player reads, not the request's reason
        list[0].GetProperty("author").GetString().Should().Be("Marta");
        var sanctionId = list[0].GetProperty("id").GetGuid();

        // another account's sanction is not lifted by naming this account
        var wrong = await PostAsync(Request(new LiftSanctionCommand(account2, sanctionId), "recurso.rever"), ct);
        State(wrong.Receipt).Should().Be("refused");
        var lift = Request(new LiftSanctionCommand(account1, sanctionId), "recurso.rever");
        State((await PostAsync(lift, ct)).Receipt).Should().Be("applied");
        State((await PostAsync(lift, ct)).Receipt).Should().Be("applied");
        (await read.GetFromJsonAsync<JsonElement>($"/gestao/v1/contas/{account1}/sancoes", ct))[0].GetProperty("revokedBy").GetString().Should().Be("Marta");

        // the account of a character with permissions is never sanctioned or kicked from here (the seeded Operator)
        var staff = await PostAsync(Request(new SanctionAccountCommand(QuantumCore.Auth.Persistence.Entities.Account.SeedAccountId, ManagedSanctionKind.Mute, null, "x"), "conta.silenciar"), ct);
        State(staff.Receipt).Should().Be("refused");
        staff.Receipt.GetProperty("detail").GetString().Should().Contain("equipa");
        State((await PostAsync(Request(new KickCharacterCommand(1), "personagem.expulsar"), ct)).Receipt).Should().Be("refused");
    }

    [Fact]
    public async Task AKick_ClosesTheSession_AndWaitsForThePlayerThatIsLeavingAnotherCoreAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        var (bot, _) = await server.EnterGameAsync("expulso", "Expulso", ct);
        await using var _ = bot;
        var player = server.Player("Expulso");
        var connection = (QuantumCore.Core.Networking.Connection)player.Connection;
        var characterId = player.Player.Id;
        var accountId = player.Player.AccountId;

        var (status, receipt) = await PostAsync(Request(new KickCharacterCommand(characterId), "personagem.expulsar"), ct);
        status.Should().Be(HttpStatusCode.OK);
        State(receipt).Should().Be("applied");
        await connection.Closing.WaitAsync(TestServer.ConditionTimeout, ct);

        // not in the game: refused
        State((await PostAsync(Request(new KickCharacterCommand(characterId), "personagem.expulsar"), ct)).Receipt).Should().Be("refused");
        State((await PostAsync(Request(new KickCharacterCommand(4_000_000), "personagem.expulsar"), ct)).Receipt).Should().Be("refused");

        // the player is on another core: this one has no session, the key says so, and the command ends when that core lets go of it
        var shared = server.Services.GetRequiredService<ICacheManager>().Shared;
        await shared.SetAsync($"account:token:{accountId}", 1, TimeSpan.FromMinutes(1));
        var pending = Request(new KickCharacterCommand(characterId), "personagem.expulsar");
        var sending = PostAsync(pending, ct);
        await Task.Delay(700, ct);
        await shared.DelAsync($"account:token:{accountId}");
        var finished = await sending;
        State(finished.Receipt).Should().Be("applied");
    }

    [Fact]
    public async Task AFullQueue_RefusesTheCommand_WithAReceiptAndNoEffectAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync(new() { ["Management:Commands:QueueSize"] = "1", ["Management:Commands:MaxPerHour"] = "1000" });
        var results = await Task.WhenAll(Enumerable.Range(0, 60).Select(i => PostAsync(Request(new SendNoticeCommand("n" + i), "aviso.enviar") with { AuthorId = "a" + i }, ct)));
        var full = results.Where(r => r.Status == HttpStatusCode.ServiceUnavailable).ToList();
        full.Should().NotBeEmpty();
        full.Should().OnlyContain(r => State(r.Receipt) == "refused");
        results.Where(r => r.Status == HttpStatusCode.OK).Should().OnlyContain(r => State(r.Receipt) == "applied");
        using var read = Http(Read);
        var id = full[0].Receipt.GetProperty("id").GetGuid();
        State(await read.GetFromJsonAsync<JsonElement>($"/gestao/v1/comandos/{id}", ct)).Should().Be("refused");
    }

    [Fact]
    public async Task AfterARestart_AnAcceptedSanction_IsResolvedByAskingTheAuthServer_NeverRefusedBlindAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        await server.CreateAccountAsync("reinicio");
        Guid account;
        var done = Guid.NewGuid();
        var lost = Guid.NewGuid();
        var notice = Guid.NewGuid();
        await using (var scope = server.Services.CreateAsyncScope())
        {
            account = (await scope.ServiceProvider.GetRequiredService<IAccountManager>().FindByNameAsync("reinicio"))!.Id;
            // the sanction was written (with the command's id) and the server fell before the receipt said so
            await scope.ServiceProvider.GetRequiredService<ISanctionService>().ApplyAsync(account, SanctionKind.MUTE, "x", "Marta", null, done, ct);
            var db = scope.ServiceProvider.GetRequiredService<GameDbContext>();
            ManagementCommandEntry Row(Guid id, string type) => new()
            {
                Id = id, ContentHash = "h", Type = type, AuthorId = "staff-1", AuthorName = "Marta", Permission = "p", Reason = "r", State = 1,
                ExpiresAt = DateTime.UtcNow.AddMinutes(1), AuditHash = "", CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow,
            };
            db.ManagementCommands.AddRange(Row(done, "sanction-account"), Row(lost, "sanction-account"), Row(notice, "send-notice"));
            await db.SaveChangesAsync(ct);
        }

        await server.Services.GetRequiredService<ManagementCommandService>().RecoverAsync(startup: true, ct);

        using var read = Http(Read);
        State(await read.GetFromJsonAsync<JsonElement>($"/gestao/v1/comandos/{done}", ct)).Should().Be("applied");
        State(await read.GetFromJsonAsync<JsonElement>($"/gestao/v1/comandos/{lost}", ct)).Should().Be("refused"); // it never got to the auth database
        State(await read.GetFromJsonAsync<JsonElement>($"/gestao/v1/comandos/{notice}", ct)).Should().Be("refused");
        // and asking again for the one that was done does not give a second sanction
        await using var again = server.Services.CreateAsyncScope();
        var sanctions = again.ServiceProvider.GetRequiredService<ISanctionService>();
        await sanctions.ApplyAsync(account, SanctionKind.MUTE, "x", "Marta", null, done, ct);
        (await sanctions.HistoryAsync(account, ct)).Should().HaveCount(1);
    }

    [Fact]
    public async Task TheTickQueue_TakesNoMoreThanTheLimitPerTickAsync()
    {
        var queue = new ManagementTickQueue(2);
        var ran = 0;
        var tasks = Enumerable.Range(0, 5).Select(_ => queue.RunAsync(() => ran++)).ToList();
        queue.Drain().Should().Be(2);
        ran.Should().Be(2);
        queue.Drain().Should().Be(2);
        queue.Drain().Should().Be(1);
        await Task.WhenAll(tasks);
        ran.Should().Be(5);
        var boom = queue.RunAsync(() => throw new InvalidOperationException());
        queue.Drain();
        #pragma warning disable VSTHRD003
        var failure = await Record.ExceptionAsync(() => boom);
#pragma warning restore VSTHRD003
        failure.Should().BeOfType<InvalidOperationException>();
    }

    // ---- the account of the player ----

    private static async Task<string> LoginAsync(TestServer server, string name, string password, CancellationToken ct)
    {
        await using var auth = await PacketConnection.ConnectAsync("auth", server.Auth, Client.GetPacketReader(HostingOptions.MODE_AUTH),
            (_, _, _) => { }, Client.DefaultTimeout, ct);
        await auth.WaitForAsync<GcPhase>(p => p.Phase == EPhase.AUTH, Client.DefaultTimeout, ct);
        await auth.SendAsync(new LoginRequest { Username = name, Password = password, EncryptKey = new uint[4] }, ct);
        var reply = await auth.WaitForAsync<object>(p => p is LoginSuccess or LoginFailed, Client.DefaultTimeout, ct);
        return reply is LoginFailed failed ? failed.Status : "OK";
    }

    [Fact]
    public async Task TheSiteAccount_IsBornUnconfirmed_EntersTheGameOnlyAfterConfirming_AndKeepsItsRulesAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync(hosting: (mode, o) => { if (mode == HostingOptions.MODE_AUTH) o.MaxLoginFailuresPerIp = 10_000; });
        using var site = Http(Site);
        const string address = "203.0.113.9";
        var next = 0;
        async Task<JsonElement> JsonAsync(HttpResponseMessage response) => await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        async Task<string> RegisterAsync(string name, string email, string password, string? ip = null) =>
            (await JsonAsync(await site.PostAsJsonAsync("/gestao/v1/contas", new { userName = name, email, password, playerAddress = ip ?? "192.0.2." + ++next }, ct))).GetProperty("result").GetString()!;

        (await RegisterAsync("novato", "novato@exemplo.pt", "palavra-passe1")).Should().Be("criada");
        (await RegisterAsync("NOVATO", "outro@exemplo.pt", "palavra-passe1")).Should().Be("nome-ocupado");
        (await RegisterAsync("outro", "Novato@Exemplo.pt", "palavra-passe1")).Should().Be("email-ocupado");
        (await RegisterAsync("curta", "c@exemplo.pt", "curta")).Should().Be("recusada");
        (await RegisterAsync("espaco no nome", "d@exemplo.pt", "palavra-passe1")).Should().Be("recusada");
        (await RegisterAsync("semarroba", "sem-arroba", "palavra-passe1")).Should().Be("recusada");

        var check = await JsonAsync(await site.PostAsJsonAsync("/gestao/v1/contas/verificar", new { userName = "novato", password = "palavra-passe1", playerAddress = address }, ct));
        check.GetProperty("outcome").GetString().Should().Be("certa");
        check.GetProperty("emailConfirmed").GetBoolean().Should().BeFalse();
        check.GetProperty("loginAllowed").GetBoolean().Should().BeFalse(); // identifies itself, does not enter
        var id = check.GetProperty("accountId").GetGuid();
        (await LoginAsync(server, "novato", "palavra-passe1", ct)).Should().Be("BLOCK");

        (await site.PostAsync($"/gestao/v1/contas/minha/{id}/confirmar-email", null, ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await site.PostAsync($"/gestao/v1/contas/minha/{id}/confirmar-email", null, ct)).StatusCode.Should().Be(HttpStatusCode.OK); // harmless
        var shared = server.Services.GetRequiredService<ICacheManager>().Shared;
        (await LoginAsync(server, "novato", "palavra-passe1", ct)).Should().Be("OK");
        await shared.DelAsync($"account:token:{id}"); // the bot does not enter the game: let the next login through

        // the new password: the old one stops working; the answer to the site never carries the hash
        (await site.PutAsJsonAsync($"/gestao/v1/contas/minha/{id}/palavra-passe", new { password = "curta" }, ct)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await site.PutAsJsonAsync($"/gestao/v1/contas/minha/{id}/palavra-passe", new { password = "nova-palavra-2" }, ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await LoginAsync(server, "novato", "palavra-passe1", ct)).Should().Be("WRONGPWD");
        (await LoginAsync(server, "novato", "nova-palavra-2", ct)).Should().Be("OK");
        await shared.DelAsync($"account:token:{id}");
        var own = await site.GetStringAsync($"/gestao/v1/contas/minha/{id}", ct);
        own.Should().Contain("novato@exemplo.pt").And.NotContainEquivalentOf("password").And.NotContain("$2");
        (await JsonAsync(await site.PostAsJsonAsync("/gestao/v1/contas/contacto", new { text = "NOVATO@exemplo.pt" }, ct))).GetProperty("id").GetGuid().Should().Be(id);

        // delete: 30 days, asking again does not move it, the game is closed meanwhile and the site still identifies the account; giving up opens it
        var first = await JsonAsync(await site.PostAsync($"/gestao/v1/contas/minha/{id}/apagar", null, ct));
        await Task.Delay(1100, ct);
        var second = await JsonAsync(await site.PostAsync($"/gestao/v1/contas/minha/{id}/apagar", null, ct));
        second.GetProperty("dueUtc").GetDateTime().Should().Be(first.GetProperty("dueUtc").GetDateTime());
        first.GetProperty("dueUtc").GetDateTime().Should().BeCloseTo(DateTime.UtcNow.AddDays(30), TimeSpan.FromMinutes(1));
        (await LoginAsync(server, "novato", "nova-palavra-2", ct)).Should().Be("BLOCK");
        (await JsonAsync(await site.PostAsJsonAsync("/gestao/v1/contas/verificar", new { userName = "novato", password = "nova-palavra-2", playerAddress = address }, ct)))
            .GetProperty("outcome").GetString().Should().Be("certa");
        (await site.DeleteAsync($"/gestao/v1/contas/minha/{id}/apagar", ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await LoginAsync(server, "novato", "nova-palavra-2", ct)).Should().Be("OK");

        // an unconfirmed account that is over 24 hours old frees its name and email
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
            (await RegisterAsync("velho", "velho@exemplo.pt", "palavra-passe1")).Should().Be("criada");
            await db.Accounts.Where(a => a.Username == "velho").ExecuteUpdateAsync(s => s.SetProperty(a => a.CreatedAt, DateTime.UtcNow.AddHours(-25)), ct);
        }

        (await RegisterAsync("velho", "velho@exemplo.pt", "palavra-passe1")).Should().Be("criada");
        // five registrations an hour from one address
        for (var i = 0; i < 6; i++) await RegisterAsync("rapido" + i, $"r{i}@exemplo.pt", "palavra-passe1", "198.51.100.7");
        (await RegisterAsync("rapido9", "r9@exemplo.pt", "palavra-passe1", "198.51.100.7")).Should().Be("tentativas-a-mais");

        // the site credential does not read the staff's data, and a body over the limit is refused
        (await site.GetAsync("/gestao/v1/jogadores", ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await site.PostAsync("/gestao/v1/contas", new ByteArrayContent(new byte[100_000]), ct)).StatusCode.Should().BeOneOf(HttpStatusCode.BadRequest, HttpStatusCode.RequestEntityTooLarge);
    }
}
