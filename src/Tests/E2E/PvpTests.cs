using AwesomeAssertions;
using QuantumCore.API.Packets;
using QuantumCore.HeadlessClient;
using Xunit;

namespace E2E;

/// <summary>S1-11: a duel needs both players' /pvp; before that a hit does nothing</summary>
public sealed class PvpTests(TestServer server) : IClassFixture<TestServer>
{
    [Fact]
    public async Task Pvp_HitsOnlyAfterBothAgreeAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (red, _) = await server.EnterGameAsync("duelo1", "Duelo1", ct);
        await using var _ = red;
        var (blue, _) = await server.EnterGameAsync("duelo2", "Duelo2", ct);
        await using var __ = blue;
        var redPlayer = server.Player("Duelo1");
        var bluePlayer = server.Player("Duelo2");
        redPlayer.Empire.Should().Be(bluePlayer.Empire);
        var health = bluePlayer.Health;

        await red.SendAsync(new Attack { Vid = bluePlayer.Vid }, ct);
        await red.SyncAsync(ct);
        bluePlayer.Health.Should().Be(health, "no duel yet");

        await red.ChatAsync("/pvp Duelo2", ct);
        await blue.WaitForAsync<Pvp>(p => p.Mode == 1, HeadlessClient.DefaultTimeout, ct);
        await red.SendAsync(new Attack { Vid = bluePlayer.Vid }, ct);
        await red.SyncAsync(ct);
        bluePlayer.Health.Should().Be(health, "only one side asked");

        await blue.ChatAsync("/pvp Duelo1", ct);
        await red.WaitForAsync<Pvp>(p => p.Mode == 2, HeadlessClient.DefaultTimeout, ct);
        var hit = await red.AttackAsync(bluePlayer.Vid, ct);
        hit.Damage.Should().BePositive();
    }
}
