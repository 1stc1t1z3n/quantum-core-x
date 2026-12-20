using AwesomeAssertions;
using QuantumCore;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.API.Packets.Skills;
using QuantumCore.HeadlessClient;
using Xunit;

namespace E2E;

/// <summary>
/// S2-26: a client of ours sends its version before the login, and one below <c>Hosting:MinClientVersion</c> is
/// refused with "VERSION" and the version it needs. An original client sends none, and logs in while
/// <c>AllowLegacyClient</c> is on (the default; every other E2E logs in that way).
/// </summary>
public sealed class ClientVersionTests
{
    private static readonly System.Version Min = new(1, 2, 0);

    [Fact]
    public async Task BelowTheMinimum_IsRefusedWithTheVersionItNeeds_AtOrAbove_PlaysAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync(allowLegacy: true);

        var old = () => LoginAsync(server, "antiga", new System.Version(1, 1, 9), ct);
        (await old.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should()
            .Be("Login of antiga failed: VERSION (the server needs version 1.2.0)");
        server.Logs.Should().Contain(l => l.Contains("Login of antiga") &&
                                          l.Contains("refused: client version 1.1.9, at least 1.2.0"));

        await using (var current = await LoginAsync(server, "atual", Min, ct))
        {
            await current.CreateOrSelectCharacterAsync("Atual", EPlayerClassGendered.WARRIOR_MALE, ct);
            await current.EnterGameAsync(ct);
            await current.WaitForAsync<SkillLevels>(null, HeadlessClient.DefaultTimeout, ct);
        }

        // the original client, with AllowLegacyClient on: logs in as before
        await using var legacy = await LoginAsync(server, "classica", null, ct);
        legacy.Characters.Should().NotBeNull();
    }

    [Fact]
    public async Task LegacyClientsOff_TheOriginalClientIsRefused_WithoutAPacketItDoesNotKnowAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await StartAsync(allowLegacy: false);

        var legacy = () => LoginAsync(server, "semversao", null, ct);
        (await legacy.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should()
            .Be("Login of semversao failed: VERSION", "no MinClientVersion: the original client does not know 0xF2");
        server.Logs.Should().Contain(l => l.Contains("Login of semversao") && l.Contains("none (original client)"));

        await using var newer = await LoginAsync(server, "nova", new System.Version(1, 3, 0), ct);
        newer.Characters.Should().NotBeNull();
    }

    private static async Task<TestServer> StartAsync(bool allowLegacy)
    {
        var server = new TestServer
        {
            Hosting = (_, opts) =>
            {
                opts.MinClientVersion = Min;
                opts.AllowLegacyClient = allowLegacy;
            }
        };
        await server.InitializeAsync();
        return server;
    }

    private static async Task<HeadlessClient> LoginAsync(TestServer server, string username,
        System.Version? version, CancellationToken ct)
    {
        await server.CreateAccountAsync(username);
        return await HeadlessClient.ConnectAsync(server.Auth, server.Game, username, TestServer.Password,
            clientVersion: version, cancellationToken: ct);
    }
}
