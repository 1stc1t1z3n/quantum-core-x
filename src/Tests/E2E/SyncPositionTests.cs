using AwesomeAssertions;
using QuantumCore.API.Packets;
using QuantumCore.HeadlessClient;
using Xunit;

namespace E2E;

/// <summary>
/// S2-08: the client syncs the position of the characters it pushed (knockback, CG SyncPosition), and the server
/// sends it on to the players around (GC SyncPosition), with the original's checks (input_main.cpp SyncPosition).
/// The victims are players: they stand still, so the checks do not depend on a monster's wandering.
/// </summary>
public sealed class SyncPositionTests(TestServer server) : IClassFixture<TestServer>
{
    [Fact]
    public async Task Knockback_IsSeenByTheNeighboursAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (pusher, _) = await server.EnterGameAsync("empurra", "Empurra", ct);
        await using var _1 = pusher;
        var (pushed, _) = await server.EnterGameAsync("empurrado", "Empurrado", ct);
        await using var _2 = pushed;
        var (watcher, _) = await server.EnterGameAsync("vigia", "Vigia", ct);
        await using var _3 = watcher;
        var owner = server.Player("Empurra");
        var victim = server.Player("Empurrado");
        await watcher.WaitForAsync<SpawnCharacter>(s => s.Vid == victim.Vid, HeadlessClient.DefaultTimeout, ct);
        await pusher.WaitForAsync<SpawnCharacter>(s => s.Vid == victim.Vid, HeadlessClient.DefaultTimeout, ct);

        var (x, y) = (victim.PositionX + 150, victim.PositionY - 50);
        await pusher.SendAsync(new SyncPosition { Data = Element(victim.Vid, x, y) }, ct);

        var sync = await watcher.WaitForAsync<SyncPositionOut>(null, HeadlessClient.DefaultTimeout, ct);
        sync.Data.Should().Equal(Element(victim.Vid, x, y));
        await watcher.WaitForAsync<SyncOwnership>(o => o.OwnerVid == owner.Vid && o.VictimVid == victim.Vid,
            HeadlessClient.DefaultTimeout, ct);
        await pushed.WaitForAsync<SyncOwnership>(o => o.OwnerVid == owner.Vid && o.VictimVid == victim.Vid,
            HeadlessClient.DefaultTimeout, ct);
        (victim.PositionX, victim.PositionY).Should().Be((x, y));

        // the pusher's own client already shows the push: it does not get it back
        await TickBarrierAsync(pusher, victim.Vid, ct);
        pusher.PacketLog.Select(p => p.Packet).OfType<SyncPositionOut>().Should().BeEmpty();
    }

    [Fact]
    public async Task VictimSyncedByAnotherClient_IsNotTakenWithinThreeSecondsAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (first, _) = await server.EnterGameAsync("primeiro", "Primeiro", ct);
        await using var _1 = first;
        var (second, _) = await server.EnterGameAsync("segundo", "Segundo", ct);
        await using var _2 = second;
        var (pushed, _) = await server.EnterGameAsync("alvo", "Alvo", ct);
        await using var _3 = pushed;
        var victim = server.Player("Alvo");
        await second.WaitForAsync<SpawnCharacter>(s => s.Vid == victim.Vid, HeadlessClient.DefaultTimeout, ct);
        await first.WaitForAsync<SpawnCharacter>(s => s.Vid == victim.Vid, HeadlessClient.DefaultTimeout, ct);

        var (x, y) = (victim.PositionX + 100, victim.PositionY);
        await first.SendAsync(new SyncPosition { Data = Element(victim.Vid, x, y) }, ct);
        await second.WaitForAsync<SyncPositionOut>(null, HeadlessClient.DefaultTimeout, ct);

        await second.SendAsync(new SyncPosition { Data = Element(victim.Vid, x + 100, y) }, ct);
        await TickBarrierAsync(second, victim.Vid, ct);

        (victim.PositionX, victim.PositionY).Should().Be((x, y), "the first client syncs the victim for 3 s");
        await TickBarrierAsync(first, victim.Vid, ct);
        first.PacketLog.Select(p => p.Packet).OfType<SyncPositionOut>().Should().BeEmpty();
    }

    [Fact]
    public async Task SyncFarFromTheVictim_ClosesTheConnectionAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (cheater, _) = await server.EnterGameAsync("batoteiro", "Batoteiro", ct);
        await using var _1 = cheater;
        var (pushed, _) = await server.EnterGameAsync("longe", "Longe", ct);
        await using var _2 = pushed;
        var victim = server.Player("Longe");
        await cheater.WaitForAsync<SpawnCharacter>(s => s.Vid == victim.Vid, HeadlessClient.DefaultTimeout, ct);
        var (x, y) = (victim.PositionX, victim.PositionY);

        // more than 2500 units from where the server has the victim
        await cheater.SendAsync(new SyncPosition { Data = Element(victim.Vid, x + 2700, y) }, ct);

        await TestServer.WaitUntilAsync(() => Task.FromResult(server.World.GetPlayer("Batoteiro") is null),
            "the cheater was disconnected", ct);
        (victim.PositionX, victim.PositionY).Should().Be((x, y));
    }

    private static byte[] Element(uint vid, int x, int y) =>
        [.. BitConverter.GetBytes(vid), .. BitConverter.GetBytes(x), .. BitConverter.GetBytes(y)];

    /// <summary>Returns once the tick has run what the bot sent before (a TargetChange is answered on the tick)</summary>
    private static async Task TickBarrierAsync(HeadlessClient bot, uint vid, CancellationToken ct)
    {
        await bot.SendAsync(new TargetChange { TargetVid = vid }, ct);
        await bot.WaitForAsync<SetTarget>(t => t.TargetVid == vid, HeadlessClient.DefaultTimeout, ct);
    }
}
