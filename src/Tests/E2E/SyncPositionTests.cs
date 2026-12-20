using AwesomeAssertions;
using QuantumCore.API.Packets;
using QuantumCore.HeadlessClient;
using Xunit;

namespace E2E;

/// <summary>
/// S2-08: the client syncs the position of the characters it pushed (knockback, CG SyncPosition), and the server
/// sends it on to the players around (GC SyncPosition), with the original's checks (input_main.cpp SyncPosition).
/// The victims are players: they stand still, so the checks do not depend on a monster's wandering. A knockback
/// comes from a hit: the pusher duels the victim and hits it first, and each hit allows one sync.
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
        await HitAsync(pusher, "Empurra", pushed, "Empurrado", victim.Vid, ct);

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
        await HitAsync(first, "Primeiro", pushed, "Alvo", victim.Vid, ct);

        var (x, y) = (victim.PositionX + 100, victim.PositionY);
        await first.SendAsync(new SyncPosition { Data = Element(victim.Vid, x, y) }, ct);
        await second.WaitForAsync<SyncPositionOut>(null, HeadlessClient.DefaultTimeout, ct);

        // the second one hits it too: still not its victim to sync for 3 s
        await HitAsync(second, "Segundo", pushed, "Alvo", victim.Vid, ct);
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
        await HitAsync(cheater, "Batoteiro", pushed, "Longe", victim.Vid, ct);
        var (x, y) = (victim.PositionX, victim.PositionY);

        // more than 2500 units from where the server has the victim
        await cheater.SendAsync(new SyncPosition { Data = Element(victim.Vid, x + 2700, y) }, ct);

        await TestServer.WaitUntilAsync(() => Task.FromResult(server.World.GetPlayer("Batoteiro") is null),
            "the cheater was disconnected", ct);
        (victim.PositionX, victim.PositionY).Should().Be((x, y));
    }

    /// <summary>
    /// From the review of #173: without a hit, the syncs of a client next to its victim are ignored (it moved the
    /// victim 2400 units for each, 12 000 in all); after one hit, only the first one counts. The client stays.
    /// </summary>
    [Fact]
    public async Task OwnerDragsAPlayerFarAway_OnlyOneSyncForEachHitAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (pusher, _) = await server.EnterGameAsync("arrasta", "Arrasta", ct);
        await using var _1 = pusher;
        var (pushed, _) = await server.EnterGameAsync("arrastado", "Arrastado", ct);
        await using var _2 = pushed;
        var owner = server.Player("Arrasta");
        var victim = server.Player("Arrastado");
        await pusher.WaitForAsync<SpawnCharacter>(s => s.Vid == victim.Vid, HeadlessClient.DefaultTimeout, ct);
        var (startX, ownerX, ownerY) = (victim.PositionX, owner.PositionX, owner.PositionY);

        await DragAsync();
        victim.PositionX.Should().Be(startX, "no hit, no knockback");

        await HitAsync(pusher, "Arrasta", pushed, "Arrastado", victim.Vid, ct);
        await DragAsync();

        server.World.GetPlayer("Arrasta").Should().NotBeNull();
        (owner.PositionX, owner.PositionY).Should().Be((ownerX, ownerY));
        (victim.PositionX - startX).Should().Be(2400, "one hit, one knockback");

        async Task DragAsync()
        {
            for (var i = 1; i <= 5; i++)
            {
                await pusher.SendAsync(new SyncPosition
                {
                    Data = Element(victim.Vid, victim.PositionX + 2400, victim.PositionY)
                }, ct);
                await TickBarrierAsync(pusher, victim.Vid, ct);
                await Task.Delay(80, ct); // past the 50 ms of "too often"
            }
        }
    }

    /// <summary>Both agree to a duel (/pvp, as PvpTests), then one normal hit that lands</summary>
    private async Task HitAsync(HeadlessClient attacker, string attackerName, HeadlessClient victim,
        string victimName, uint victimVid, CancellationToken ct)
    {
        var attackerVid = server.Player(attackerName).Vid;
        bool Between(Pvp p) => (p.VidSrc == attackerVid && p.VidDst == victimVid) ||
                               (p.VidSrc == victimVid && p.VidDst == attackerVid);
        await attacker.ChatAsync($"/pvp {victimName}", ct);
        await victim.WaitForAsync<Pvp>(p => p.Mode == 1 && Between(p), HeadlessClient.DefaultTimeout, ct);
        await victim.ChatAsync($"/pvp {attackerName}", ct);
        await attacker.WaitForAsync<Pvp>(p => p.Mode == 2 && Between(p), HeadlessClient.DefaultTimeout, ct);
        (await attacker.AttackAsync(victimVid, ct)).Damage.Should().BePositive();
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
