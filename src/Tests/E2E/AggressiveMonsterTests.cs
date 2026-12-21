using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using QuantumCore.API;
using QuantumCore.API.Game.Types.Monsters;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.API.Packets;
using QuantumCore.HeadlessClient;
using Xunit;

namespace E2E;

/// <summary>An aggressive monster attacks who walks up to it, not only who appears next to it</summary>
public sealed class AggressiveMonsterTests(TestServer server) : IClassFixture<TestServer>
{
    [Fact]
    public async Task BotWalksUpToAggressiveMonster_IsAttackedAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, _) = await server.EnterGameAsync("provocado", "Provocado", ct);
        await using var _ = bot;
        var player = server.Player("Provocado");

        // this server's own wild dog (one per test class): aggressive, with the sight of 2000 of a mob_proto
        var proto = server.Services.GetRequiredService<IMonsterManager>().GetMonster(TestServer.WildDog)!;
        proto.AiFlag |= EAiFlags.AGGRESSIVE;
        proto.AggressiveSight = 2000;
        var dog = server.SpawnMonster(TestServer.WildDog, player.PositionX + 4500, player.PositionY);
        await bot.WaitForAsync<SpawnCharacter>(s => s.Vid == dog.Vid, HeadlessClient.DefaultTimeout, ct);

        // in view, out of its sight: it does not come
        await bot.SyncAsync(ct);
        await Task.Delay(500, ct);
        dog.Target.Should().BeNull();

        // it walks, a step at a time (the server limits the speed), from 4500 to 900 from the dog
        for (var x = player.PositionX + 300; x <= TestServer.StartX + 3600; x += 300)
        {
            var next = x;
            await bot.MoveToAsync(next, player.PositionY, ct);
            await TestServer.WaitUntilAsync(() => Task.FromResult(player.PositionX == next), "the step", ct);
            await Task.Delay(300, ct); // the pace of the walk
        }

        await bot.WaitForAsync<CharacterMoveOut>(
            m => m.Vid == dog.Vid && m.MovementType == CharacterMovementType.ATTACK,
            HeadlessClient.DefaultTimeout, ct);
        dog.Target.Should().Be(player);
    }
}
