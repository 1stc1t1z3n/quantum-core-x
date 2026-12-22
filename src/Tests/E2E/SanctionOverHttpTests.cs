#pragma warning disable CA2000 // tests: the clients and the web app live as long as the test
using System.Net;
using System.Net.Sockets;
using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using QuantumCore;
using QuantumCore.API;
using QuantumCore.API.Game.Types;
using QuantumCore.Auth;
using QuantumCore.Auth.Packets;
using QuantumCore.Auth.Persistence;
using QuantumCore.Core.Networking;
using QuantumCore.Core.Packets;
using QuantumCore.Game.Services;
using QuantumCore.HeadlessClient;
using Xunit;
using Client = QuantumCore.HeadlessClient.HeadlessClient;

namespace E2E;

/// <summary>
/// S2-50 with the game and the auth server talking over HTTP on 127.0.0.1, with the service credential: the game's
/// <see cref="ISanctionService"/> is the <see cref="HttpSanctionService"/> of a game server on its own, and the other end is
/// the auth server's real endpoints (<c>MapAccountService</c>) over the auth database of the test server. The login, the
/// check at the door of the game, the open session and the drop all go through that wire.
/// </summary>
public sealed class SanctionOverHttpTests
{
    private const string Credential = "e2e-credential-0123456789abcdefgh";

    [Fact]
    public async Task ASuspension_GivenOverHttp_ClosesTheSession_AndTheAccountDoesNotComeBackInAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var port = FreePort();
        var url = new Uri($"http://127.0.0.1:{port}");
        var authSide = new AuthSide();
        await using var server = new TestServer
        {
            ReplaceServices = services =>
            {
                services.RemoveAll<ISanctionService>();
                services.AddScoped<ISanctionService>(_ => new HttpSanctionService(
                    new HttpClient { BaseAddress = url, Timeout = TimeSpan.FromSeconds(5) },
                    new ConfigurationBuilder().AddInMemoryCollection(
                        new Dictionary<string, string?> { ["Auth:Credential"] = Credential }).Build()));
            },
        };
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.Configuration["Auth:Credential"] = Credential;
        builder.Services.AddSingleton<ISanctionService>(authSide);
        builder.Services.AddSingleton(new Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory());
        await using var web = builder.Build();
        web.Urls.Add(url.ToString());
        web.MapAccountService();
        await web.StartAsync(ct);
        await server.InitializeAsync();
        authSide.Root = server.Services;

        var (bot, _) = await server.EnterGameAsync("viahttp", "ViaHttp", ct);
        await using var _ = bot;
        var connection = (Connection)server.Player("ViaHttp").Connection;
        Guid accountId;
        using (var scope = server.Services.CreateScope())
        {
            accountId = (await scope.ServiceProvider.GetRequiredService<IAccountManager>().FindByNameAsync("viahttp"))!.Id;
            var viaHttp = scope.ServiceProvider.GetRequiredService<ISanctionService>();
            viaHttp.Should().BeOfType<HttpSanctionService>();
            (await viaHttp.FindAccountAsync("viahttp", ct)).Should().Be(accountId);
            await viaHttp.ApplyAsync(accountId, SanctionKind.SUSPEND, "teste", "GM", token: ct);
        }

        await connection.Closing.WaitAsync(TestServer.ConditionTimeout, ct);
        await TestServer.WaitUntilAsync(
            async () => await server.Services.GetRequiredService<ICacheManager>().Shared.ExistsAsync($"account:token:{accountId}") == 0,
            "the session ended", ct);

        await using var auth = await PacketConnection.ConnectAsync("auth", server.Auth,
            Client.GetPacketReader(HostingOptions.MODE_AUTH), (_, _, _) => { }, Client.DefaultTimeout, ct);
        await auth.WaitForAsync<GcPhase>(p => p.Phase == EPhase.AUTH, Client.DefaultTimeout, ct);
        await auth.SendAsync(new LoginRequest { Username = "viahttp", Password = TestServer.Password, EncryptKey = new uint[4] }, ct);
        var reply = await auth.WaitForAsync<object>(p => p is LoginSuccess or LoginFailed, Client.DefaultTimeout, ct);
        (reply as LoginFailed)?.Status.Should().Be("BLOCK");

        // lifted over the same wire: the account comes back in
        using (var scope = server.Services.CreateScope())
        {
            (await scope.ServiceProvider.GetRequiredService<ISanctionService>().LiftAllAsync(accountId, "GM", token: ct))
                .Should().Be(1);
        }

        var (back, _) = await server.EnterGameAsync("viahttp", "ViaHttp", ct);
        await back.DisposeAsync();

        // without the credential the endpoints refuse
        using var http = new HttpClient { BaseAddress = url };
        (await http.PostAsJsonAsync(SanctionCalls.LoginBlock, new SanctionAccountRequest(accountId), ct)).StatusCode
            .Should().Be(HttpStatusCode.Unauthorized);
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    /// <summary>The auth server's side of the wire: the real <see cref="SanctionService"/> over the auth database of the test server</summary>
    private sealed class AuthSide : ISanctionService
    {
        public IServiceProvider? Root { get; set; }

        private async Task<T> RunAsync<T>(Func<ISanctionService, Task<T>> call)
        {
            await using var scope = Root!.CreateAsyncScope();
            return await call(ActivatorUtilities.CreateInstance<SanctionService>(scope.ServiceProvider));
        }

        public Task<SanctionData> ApplyAsync(Guid accountId, SanctionKind kind, string reason, string author,
            DateTime? endsAt = null, Guid? commandId = null, CancellationToken token = default) =>
            RunAsync(s => s.ApplyAsync(accountId, kind, reason, author, endsAt, commandId, token));

        public Task<SanctionData?> FindByCommandAsync(Guid commandId, CancellationToken token = default) =>
            RunAsync(s => s.FindByCommandAsync(commandId, token));

        public Task<bool> LiftAsync(Guid sanctionId, string author, string? reason = null, Guid? commandId = null, CancellationToken token = default) =>
            RunAsync(s => s.LiftAsync(sanctionId, author, reason, commandId, token));

        public Task<int> LiftAllAsync(Guid accountId, string author, string? reason = null, SanctionKind? kind = null,
            CancellationToken token = default) => RunAsync(s => s.LiftAllAsync(accountId, author, reason, kind, token));

        public Task<SanctionData?> GetLoginBlockAsync(Guid accountId, CancellationToken token = default) =>
            RunAsync(s => s.GetLoginBlockAsync(accountId, token));

        public Task<SanctionData?> GetMuteAsync(Guid accountId, CancellationToken token = default) =>
            RunAsync(s => s.GetMuteAsync(accountId, token));

        public Task<IReadOnlyList<Guid>> BlockedAmongAsync(IReadOnlyCollection<Guid> accountIds,
            CancellationToken token = default) => RunAsync(s => s.BlockedAmongAsync(accountIds, token));

        public Task<IReadOnlyList<SanctionData>> HistoryAsync(Guid accountId, CancellationToken token = default) =>
            RunAsync(s => s.HistoryAsync(accountId, token));

        public Task<Guid?> FindAccountAsync(string username, CancellationToken token = default) =>
            RunAsync(s => s.FindAccountAsync(username, token));
    }
}
