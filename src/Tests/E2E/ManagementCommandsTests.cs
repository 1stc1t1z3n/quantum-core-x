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
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Hosting;
using QuantumCore;
using QuantumCore.API;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Packets;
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

    private async Task<TestServer> StartAsync(Dictionary<string, string?>? extra = null, Action<string, HostingOptions>? hosting = null,
        Action<IServiceCollection>? replace = null)
    {
        var config = new Dictionary<string, string?>
        {
            ["Management:Address"] = "http://127.0.0.1:0", // the system gives a free port when it binds
            ["Management:Credentials:Site"] = Site,
            ["Management:Credentials:Read"] = Read,
            ["Management:Credentials:Command"] = Command,
            ["Management:Commands:PublicKeys:0"] = Convert.ToBase64String(_key.ExportSubjectPublicKeyInfo()),
        };
        foreach (var (k, v) in extra ?? []) config[k] = v;
        var server = new TestServer { Configuration = config, Hosting = hosting ?? ((_, _) => { }), ReplaceServices = replace ?? (_ => { }) };
        await server.InitializeAsync();
        _port = server.Services.GetServices<IHostedService>().OfType<ManagementServer>().Single().Port!.Value;
        return server;
    }

    private HttpClient Http(string credential)
    {
        var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{_port}") };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", credential);
        return http;
    }

    private static ManagementRequest Request(ManagedCommand command, string permission, Guid? id = null, Action<Dictionary<string, object?>>? _ = null) =>
        new(id ?? Guid.NewGuid(), command, "staff-1", "Marta", permission, "motivo interno", "realm", null, DateTime.UtcNow.AddMinutes(1), 1, "hash");

    private static (byte[] Body, string Signature) Sign(ManagementRequest request, ECDsa key)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(request, ManagementJson.Strict);
        return (body, Convert.ToBase64String(CommandSignature.Sign(body, key)));
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient http, byte[] body, string? signature, CancellationToken ct)
    {
        using var content = new ByteArrayContent(body);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        using var message = new HttpRequestMessage(HttpMethod.Post, "/management/v1/commands") { Content = content };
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
        var request = Request(new SendNoticeCommand("Manutenção às 22h"), "notice.send");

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
        State(await read.GetFromJsonAsync<JsonElement>($"/management/v1/commands/{request.Id}", ct)).Should().Be("applied");
        (await read.GetAsync($"/management/v1/commands/{Guid.NewGuid()}", ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task EveryRefusal_IsRefused_AndOnlyAValidSignatureLeavesAReceiptAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync(new() { ["Management:Commands:MaxPerHour"] = "2" });
        using var http = Http(Command);
        var notice = new SendNoticeCommand("olá");

        // no valid signature: 403 and nothing stored
        var good = Request(notice, "notice.send");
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

        await RefusedAsync(good with { Id = Guid.NewGuid(), ExpiresAtUtc = DateTime.UtcNow.AddSeconds(-1) }, "expired");
        await RefusedAsync(good with { Id = Guid.NewGuid(), ExpiresAtUtc = DateTime.UtcNow.AddMinutes(30) }, "too long");
        await RefusedAsync(good with { Id = Guid.NewGuid(), Realm = "producao" }, "another realm");
        await RefusedAsync(good with { Id = Guid.NewGuid(), Reason = " " }, "reason");
        await RefusedAsync(good with { Id = Guid.NewGuid(), Reason = new string('x', 501) }, "reason");
        await RefusedAsync(good with { Id = Guid.NewGuid(), Permission = "character.kick" }, "permission");
        await RefusedAsync(good with { Id = Guid.NewGuid(), Command = new SendNoticeCommand(new string('a', 201)) }, "text");
        await RefusedAsync(good with { Id = Guid.NewGuid(), Command = new SanctionAccountCommand(Guid.NewGuid(), ManagedSanctionKind.Ban, null, "x") }, "permission");
        await RefusedAsync(good with { Id = Guid.NewGuid(), Permission = "account.ban", Command = new SanctionAccountCommand(Guid.NewGuid(), ManagedSanctionKind.Ban,
            DateTime.UtcNow.AddDays(-1), "x") }, "future");

        // the limit per author and per type: two this hour, the third is refused (the refused ones above do not count)
        State((await PostAsync(good with { Id = Guid.NewGuid() }, ct)).Receipt).Should().Be("applied");
        State((await PostAsync(good with { Id = Guid.NewGuid() }, ct)).Receipt).Should().Be("applied");
        await RefusedAsync(good with { Id = Guid.NewGuid() }, "limit");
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

        var apply = Request(new SanctionAccountCommand(account1, ManagedSanctionKind.Suspend, DateTime.UtcNow.AddHours(1), "Uso de programa proibido"), "account.suspend");
        State((await PostAsync(apply, ct)).Receipt).Should().Be("applied");
        State((await PostAsync(apply with { AuditSeq = 2 }, ct)).Receipt).Should().Be("applied"); // a repeat: no second sanction

        using var read = Http(Read);
        var list = await read.GetFromJsonAsync<JsonElement>($"/management/v1/accounts/{account1}/sanctions", ct);
        list.GetArrayLength().Should().Be(1);
        list[0].GetProperty("kind").GetString().Should().Be("suspend");
        list[0].GetProperty("reason").GetString().Should().Be("Uso de programa proibido"); // what the player reads, not the request's reason
        list[0].GetProperty("author").GetString().Should().Be("Marta");
        var sanctionId = list[0].GetProperty("id").GetGuid();

        // another account's sanction is not lifted by naming this account
        var wrong = await PostAsync(Request(new LiftSanctionCommand(account2, sanctionId), "appeal.review"), ct);
        State(wrong.Receipt).Should().Be("refused");
        var lift = Request(new LiftSanctionCommand(account1, sanctionId), "appeal.review");
        State((await PostAsync(lift, ct)).Receipt).Should().Be("applied");
        State((await PostAsync(lift, ct)).Receipt).Should().Be("applied");
        (await read.GetFromJsonAsync<JsonElement>($"/management/v1/accounts/{account1}/sanctions", ct))[0].GetProperty("revokedBy").GetString().Should().Be("Marta");

        // the account of a character with permissions is never sanctioned or kicked from here (the seeded Operator)
        var staff = await PostAsync(Request(new SanctionAccountCommand(QuantumCore.Auth.Persistence.Entities.Account.SeedAccountId, ManagedSanctionKind.Mute, null, "x"), "account.ban"), ct);
        State(staff.Receipt).Should().Be("refused");
        staff.Receipt.GetProperty("detail").GetString().Should().Contain("staff member");
        State((await PostAsync(Request(new KickCharacterCommand(1), "character.kick"), ct)).Receipt).Should().Be("refused");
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

        var (status, receipt) = await PostAsync(Request(new KickCharacterCommand(characterId), "character.kick"), ct);
        status.Should().Be(HttpStatusCode.OK);
        State(receipt).Should().Be("applied");
        await connection.Closing.WaitAsync(TestServer.ConditionTimeout, ct);

        // not in the game: refused
        State((await PostAsync(Request(new KickCharacterCommand(characterId), "character.kick"), ct)).Receipt).Should().Be("refused");
        State((await PostAsync(Request(new KickCharacterCommand(4_000_000), "character.kick"), ct)).Receipt).Should().Be("refused");

        // the player is on another core: this one has no session, the key says so, and the command ends when that core lets go of it
        var shared = server.Services.GetRequiredService<ICacheManager>().Shared;
        await shared.SetAsync($"account:token:{accountId}", 1, TimeSpan.FromMinutes(1));
        var pending = Request(new KickCharacterCommand(characterId), "character.kick");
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
        var results = await Task.WhenAll(Enumerable.Range(0, 60).Select(i => PostAsync(Request(new SendNoticeCommand("n" + i), "notice.send") with { AuthorId = "a" + i }, ct)));
        var full = results.Where(r => r.Status == HttpStatusCode.ServiceUnavailable).ToList();
        full.Should().NotBeEmpty();
        full.Should().OnlyContain(r => State(r.Receipt) == "refused");
        results.Where(r => r.Status == HttpStatusCode.OK).Should().OnlyContain(r => State(r.Receipt) == "applied");
        using var read = Http(Read);
        var id = full[0].Receipt.GetProperty("id").GetGuid();
        State(await read.GetFromJsonAsync<JsonElement>($"/management/v1/commands/{id}", ct)).Should().Be("refused");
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
        var young = Guid.NewGuid();
        var service = server.Services.GetRequiredService<ManagementCommandService>();
        await using (var scope = server.Services.CreateAsyncScope())
        {
            account = (await scope.ServiceProvider.GetRequiredService<IAccountManager>().FindByNameAsync("reinicio"))!.Id;
            // the sanction was written (with the command's id) and the server fell before the receipt said so
            await scope.ServiceProvider.GetRequiredService<ISanctionService>().ApplyAsync(account, SanctionKind.MUTE, "x", "Marta", null, done, ct);
            var db = scope.ServiceProvider.GetRequiredService<GameDbContext>();
            ManagementCommandEntry Row(Guid id, string type, int expiresInSeconds = -300, string? owner = null) => new()
            {
                Id = id, Owner = owner ?? service.Owner, ContentHash = "h", Type = type, AuthorId = "staff-1", AuthorName = "Marta", Permission = "p", Reason = "r", State = 1,
                ExpiresAt = DateTime.UtcNow.AddSeconds(expiresInSeconds), AuditHash = "", CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow,
            };
            db.ManagementCommands.AddRange(Row(done, "sanction-account"), Row(lost, "sanction-account"), Row(notice, "send-notice"), Row(young, "sanction-account", 30));
            await db.SaveChangesAsync(ct);
        }

        await service.RecoverAsync(ct);

        using var read = Http(Read);
        State(await read.GetFromJsonAsync<JsonElement>($"/management/v1/commands/{done}", ct)).Should().Be("applied");
        State(await read.GetFromJsonAsync<JsonElement>($"/management/v1/commands/{lost}", ct)).Should().Be("refused"); // it never got to the auth database
        State(await read.GetFromJsonAsync<JsonElement>($"/management/v1/commands/{notice}", ct)).Should().Be("refused");
        // a call to the auth server may still be on its way: until the command expires (and a margin) "not there" is not an answer
        State(await read.GetFromJsonAsync<JsonElement>($"/management/v1/commands/{young}", ct)).Should().Be("accepted");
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

    [Fact]
    public async Task EachInstance_RecoversOnlyItsOwnCommands_AndTheOthersOnlyAfterTheGracePeriodAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync(new() { ["Management:Commands:RecoverOthersAfterMinutes"] = "10" });
        var first = server.Services.GetRequiredService<ManagementCommandService>();
        // a second instance (another channel) over the same database
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Management:Commands:PublicKeys:0"] = Convert.ToBase64String(_key.ExportSubjectPublicKeyInfo()),
            ["Management:Commands:ChannelId"] = "2",
            ["Management:Commands:RecoverOthersAfterMinutes"] = "10",
        }).Build();
        using var second = new ManagementCommandService(server.Services.GetRequiredService<IServiceScopeFactory>(), server.Services.GetRequiredService<ICacheManager>(),
            new ManagementTickQueue(8), config, NullLogger<ManagementCommandService>.Instance);
        second.Owner.Should().NotBe(first.Owner);

        var mine = Guid.NewGuid();
        var others = Guid.NewGuid();
        var oldOthers = Guid.NewGuid();
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GameDbContext>();
            ManagementCommandEntry Row(Guid id, string owner, int ageMinutes) => new()
            {
                Id = id, Owner = owner, ContentHash = "h", Type = "send-notice", AuthorId = "staff-1", AuthorName = "Marta", Permission = "p", Reason = "r", State = 1,
                ExpiresAt = DateTime.UtcNow.AddMinutes(-5), AuditHash = "", CreatedAt = DateTime.UtcNow.AddMinutes(-ageMinutes), UpdatedAt = DateTime.UtcNow,
            };
            db.ManagementCommands.AddRange(Row(mine, first.Owner, 1), Row(others, second.Owner, 1), Row(oldOthers, second.Owner, 30));
            await db.SaveChangesAsync(ct);
        }

        await first.RecoverAsync(ct);

        using var read = Http(Read);
        State(await read.GetFromJsonAsync<JsonElement>($"/management/v1/commands/{mine}", ct)).Should().Be("refused");
        State(await read.GetFromJsonAsync<JsonElement>($"/management/v1/commands/{others}", ct)).Should().Be("accepted"); // the other one may be doing it
        State(await read.GetFromJsonAsync<JsonElement>($"/management/v1/commands/{oldOthers}", ct)).Should().Be("refused"); // silent for too long
    }

    [Fact]
    public async Task TheHourlyLimits_AreCountedInOneStep_AndTheCeilingPerTypeIgnoresTheAuthorAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync(new() { ["Management:Commands:MaxPerHour"] = "2", ["Management:Commands:MaxPerHourPerType"] = "5" });
        var good = Request(new SendNoticeCommand("olá"), "notice.send");
        // many at once from the same author: never more than the limit gets through
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => PostAsync(good with { Id = Guid.NewGuid() }, ct)));
        results.Count(r => State(r.Receipt) == "applied").Should().BeLessThanOrEqualTo(2);
        // the author is text in the signed body: changing it does not lift the ceiling of the type
        var more = new List<string>();
        for (var i = 0; i < 8; i++) more.Add(State((await PostAsync(good with { Id = Guid.NewGuid(), AuthorId = $"staff-x{i}" }, ct)).Receipt));
        (more.Count(x => x == "applied") + results.Count(r => State(r.Receipt) == "applied")).Should().BeLessThanOrEqualTo(5);
        more.Should().Contain("refused");
    }

    [Fact]
    public async Task ANoticeFromTheSharedCache_RunsTheSameFullCheckAsTheRequestAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        var service = server.Services.GetRequiredService<ManagementCommandService>();
        string Wire(ManagementRequest r)
        {
            var (body, _) = Sign(r, _key);
            return Convert.ToBase64String(body) + "." + Convert.ToBase64String(CommandSignature.Sign(body, _key));
        }

        var good = Request(new SendNoticeCommand("olá"), "notice.send");
        service.OnSignedNotice(Wire(good with { Id = Guid.NewGuid(), Permission = "character.kick" })).Should().BeFalse();
        service.OnSignedNotice(Wire(good with { Id = Guid.NewGuid(), Command = new SendNoticeCommand(new string('a', 201)) })).Should().BeFalse();
        service.OnSignedNotice(Wire(good with { Id = Guid.NewGuid(), ExpiresAtUtc = DateTime.UtcNow.AddMinutes(30) })).Should().BeFalse(); // longer than allowed
        service.OnSignedNotice(Wire(good with { Id = Guid.NewGuid(), Reason = " " })).Should().BeFalse();
        service.OnSignedNotice(Wire(good with { Id = Guid.NewGuid() })).Should().BeTrue();
        await Task.CompletedTask;
        _ = ct;
    }

    [Fact]
    public async Task ANotice_IsShownOnce_AlthoughTheCacheGivesTheCoreItsOwnMessageBackAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        var (bot, _) = await server.EnterGameAsync("ouvinte", "Ouvinte", ct);
        await using var _ = bot;

        State((await PostAsync(Request(new SendNoticeCommand("so uma vez"), "notice.send"), ct)).Receipt).Should().Be("applied");
        await bot.WaitForAsync<ChatOutcoming>(m => m.Message.Contains("so uma vez"), HeadlessClient.DefaultTimeout, ct);

        var again = () => bot.WaitForAsync<ChatOutcoming>(m => m.Message.Contains("so uma vez"), TimeSpan.FromSeconds(1), ct);
        await again.Should().ThrowAsync<TimeoutException>("one notice, one message");
    }

    [Fact]
    public async Task ANoticeForAnotherChannel_SaysItWasPublished_NotThatItWasShownAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        var (_, receipt) = await PostAsync(Request(new SendNoticeCommand("olá"), "notice.send") with { Channel = 9 }, ct);
        State(receipt).Should().Be("applied");
        receipt.GetProperty("detail").GetString().Should().Contain("nobody confirmed");
    }

    [Fact]
    public async Task AMute_NeedsThePermissionTheDurationRequires_DecidedByTheServerAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        await server.CreateAccountAsync("calado");
        Guid account;
        await using (var scope = server.Services.CreateAsyncScope())
            account = (await scope.ServiceProvider.GetRequiredService<IAccountManager>().FindByNameAsync("calado"))!.Id;

        ManagementRequest Mute(DateTime? ends, string permission) => Request(new SanctionAccountCommand(account, ManagedSanctionKind.Mute, ends, "x"), permission);
        State((await PostAsync(Mute(DateTime.UtcNow.AddDays(1), "account.mute"), ct)).Receipt).Should().Be("applied");
        // no end, or over 7 days: the weaker permission does not pass
        var forever = await PostAsync(Mute(null, "account.mute"), ct);
        State(forever.Receipt).Should().Be("refused");
        forever.Receipt.GetProperty("detail").GetString().Should().Contain("permission");
        State((await PostAsync(Mute(DateTime.UtcNow.AddDays(8), "account.suspend"), ct)).Receipt).Should().Be("refused");
        State((await PostAsync(Mute(DateTime.UtcNow.AddDays(8), "account.ban"), ct)).Receipt).Should().Be("applied");
    }

    [Fact]
    public async Task ASanctionOnAnUnknownAccount_IsRefusedWithItsOwnReasonAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        var (_, receipt) = await PostAsync(Request(new SanctionAccountCommand(Guid.NewGuid(), ManagedSanctionKind.Ban, null, "x"), "account.ban"), ct);
        State(receipt).Should().Be("refused");
        receipt.GetProperty("detail").GetString().Should().StartWith("account-not-found");
    }

    [Fact]
    public async Task AnUnexpectedFailure_IsNotRefused_BecauseTheEffectMayBeSavedAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync(replace: services => CloseSaveTests.Decorate<ISanctionService>(services, method =>
            method == nameof(ISanctionService.ApplyAsync) ? throw new InvalidOperationException("boom") : Task.CompletedTask));
        await server.CreateAccountAsync("incerto");
        Guid account;
        await using (var scope = server.Services.CreateAsyncScope())
            account = (await scope.ServiceProvider.GetRequiredService<IAccountManager>().FindByNameAsync("incerto"))!.Id;
        var (_, receipt) = await PostAsync(Request(new SanctionAccountCommand(account, ManagedSanctionKind.Ban, null, "x"), "account.ban"), ct);
        State(receipt).Should().Be("accepted"); // not "refused": it is resolved later by asking the auth server for the id
    }

    [Fact]
    public async Task AMissingEntity_Answers404WithAStableCode_AndAMissingRouteAnEmptyOneAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync();
        using var read = Http(Read);
        async Task<string> CodeAsync(string path)
        {
            using var response = await read.GetAsync(path, ct);
            response.StatusCode.Should().Be(HttpStatusCode.NotFound);
            return await response.Content.ReadAsStringAsync(ct);
        }

        (await CodeAsync($"/management/v1/accounts/{Guid.NewGuid()}")).Should().Contain("\"error\":\"account-not-found\"");
        (await CodeAsync($"/management/v1/accounts/{Guid.NewGuid()}/sanctions")).Should().Contain("account-not-found");
        (await CodeAsync("/management/v1/characters/4000000")).Should().Contain("character-not-found");
        (await CodeAsync($"/management/v1/commands/{Guid.NewGuid()}")).Should().Contain("command-not-found");
        (await CodeAsync("/management/v1/does-not-exist")).Should().BeEmpty();
    }
}
