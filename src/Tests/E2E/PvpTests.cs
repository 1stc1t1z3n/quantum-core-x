using AwesomeAssertions;
using QuantumCore.API.Game.World;
using QuantumCore.API.Packets;
using QuantumCore.HeadlessClient;
using Xunit;

namespace E2E;

/// <summary>S1-11: a duel needs both players' /pvp; before that a hit does nothing</summary>
public sealed class PvpTests(TestServer server) : IClassFixture<TestServer>
{
    [Fact]
    public async Task Hit_BeforeTheOtherAccepts_DoesNothingAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (red, _) = await server.EnterGameAsync("duelo1", "Duelo1", ct);
        await using var _ = red;
        var (blue, _) = await server.EnterGameAsync("duelo2", "Duelo2", ct);
        await using var __ = blue;
        var target = SameEmpire("Duelo1", "Duelo2");
        var health = target.Health;

        await red.SendAsync(new Attack { Vid = target.Vid }, ct);
        await red.SyncAsync(ct);
        target.Health.Should().Be(health, "no duel yet");

        await red.ChatAsync("/pvp Duelo2", ct);
        await blue.WaitForAsync<Pvp>(p => p.Mode == 1, HeadlessClient.DefaultTimeout, ct);
        await red.SendAsync(new Attack { Vid = target.Vid }, ct);
        await red.SyncAsync(ct);
        target.Health.Should().Be(health, "only one side asked");
    }

    [Fact]
    public async Task Hit_AfterBothAgree_DealsDamageAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (red, _) = await server.EnterGameAsync("duelo3", "Duelo3", ct);
        await using var _ = red;
        var (blue, _) = await server.EnterGameAsync("duelo4", "Duelo4", ct);
        await using var __ = blue;
        var target = SameEmpire("Duelo3", "Duelo4");

        await red.ChatAsync("/pvp Duelo4", ct);
        await blue.WaitForAsync<Pvp>(p => p.Mode == 1, HeadlessClient.DefaultTimeout, ct);
        await blue.ChatAsync("/pvp Duelo3", ct);
        await red.WaitForAsync<Pvp>(p => p.Mode == 2, HeadlessClient.DefaultTimeout, ct);

        var hit = await red.AttackAsync(target.Vid, ct);
        hit.Damage.Should().BePositive();
    }

    /// <summary>The second player, after checking both are of the same empire (another empire needs no duel)</summary>
    private IPlayerEntity SameEmpire(string attacker, string victim)
    {
        var target = server.Player(victim);
        server.Player(attacker).Empire.Should().Be(target.Empire);
        return target;
    }
}
