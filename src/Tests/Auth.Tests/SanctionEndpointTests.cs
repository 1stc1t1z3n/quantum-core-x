#pragma warning disable CA2000, CA2234, xUnit1051 // tests: servers and clients live as long as the test
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using QuantumCore;
using QuantumCore.API;
using QuantumCore.Auth;
using AwesomeAssertions;
using Xunit;

namespace Auth.Tests;

/// <summary>S2-50: the sanctions the game asks the auth server for: the credential, the bodies and the answers</summary>
public sealed class SanctionEndpointTests : IAsyncLifetime
{
    private const string Credential = "test-credential-0123456789abcdef";
    private static readonly Guid Account = Guid.NewGuid();
    private readonly ISanctionService _sanctions = Substitute.For<ISanctionService>();
    private WebApplication _app = null!;
    private HttpClient _http = null!;

    public async ValueTask InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.Configuration["Auth:Credential"] = Credential;
        builder.Services.AddSingleton(_sanctions);
        _app = builder.Build();
        _app.Urls.Add("http://127.0.0.1:0");
        _app.MapAccountService();
        await _app.StartAsync(TestContext.Current.CancellationToken);
        _http = new HttpClient { BaseAddress = new Uri(_app.Urls.First()) };
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Credential);
    }

    public async ValueTask DisposeAsync()
    {
        _http.Dispose();
        await _app.DisposeAsync();
    }

    [Fact]
    public async Task WithoutTheCredential_EveryCallIsRefusedAsync()
    {
        _http.DefaultRequestHeaders.Authorization = null;
        foreach (var path in new[] { SanctionCalls.Apply, SanctionCalls.Lift, SanctionCalls.LiftAll, SanctionCalls.LoginBlock,
                     SanctionCalls.Mute, SanctionCalls.BlockedAmong, SanctionCalls.History, SanctionCalls.FindAccount })
        {
            (await _http.PostAsJsonAsync(path, new SanctionAccountRequest(Account), TestContext.Current.CancellationToken))
                .StatusCode.Should().Be(HttpStatusCode.Unauthorized, path);
        }

        _sanctions.ReceivedCalls().Should().BeEmpty();
    }

    [Fact]
    public async Task ABadBody_IsRefused_AndNothingIsGivenAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        (await _http.PostAsJsonAsync(SanctionCalls.Apply,
                new ApplySanctionRequest(Account, SanctionKind.BAN, "", "GM", null), ct)).StatusCode
            .Should().Be(HttpStatusCode.BadRequest, "no reason");
        (await _http.PostAsJsonAsync(SanctionCalls.Apply,
                new ApplySanctionRequest(Account, (SanctionKind)99, "x", "GM", null), ct)).StatusCode
            .Should().Be(HttpStatusCode.BadRequest, "no such kind");
        (await _http.PostAsync(SanctionCalls.LoginBlock, new StringContent("não é json"), ct)).StatusCode
            .Should().Be(HttpStatusCode.BadRequest);
        _sanctions.ApplyAsync(Account, SanctionKind.SUSPEND, "x", "GM", Arg.Any<DateTime?>(), Arg.Any<Guid?>(), Arg.Any<CancellationToken>())
            .Returns<SanctionData>(_ => throw new ArgumentOutOfRangeException("endsAt"));
        (await _http.PostAsJsonAsync(SanctionCalls.Apply,
                new ApplySanctionRequest(Account, SanctionKind.SUSPEND, "x", "GM", DateTime.UtcNow.AddDays(-1)), ct))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest, "an end in the past");
    }

    [Fact]
    public async Task TheCalls_GoThroughToTheServiceAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var data = new SanctionData(Guid.NewGuid(), Account, SanctionKind.MUTE, "r", "GM", DateTime.UtcNow, null, null, null, null);
        _sanctions.GetMuteAsync(Account, Arg.Any<CancellationToken>()).Returns(data);
        _sanctions.BlockedAmongAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>())
            .Returns<IReadOnlyList<Guid>>([Account]);

        var mute = await (await _http.PostAsJsonAsync(SanctionCalls.Mute, new SanctionAccountRequest(Account), ct))
            .Content.ReadFromJsonAsync<SanctionValue<SanctionData>>(ct);
        var blocked = await (await _http.PostAsJsonAsync(SanctionCalls.BlockedAmong, new BlockedAmongRequest([Account]), ct))
            .Content.ReadFromJsonAsync<List<Guid>>(ct);

        mute!.Value!.Kind.Should().Be(SanctionKind.MUTE);
        blocked.Should().Equal(Account);
    }
}
