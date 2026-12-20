using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using QuantumCore.API;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Game.Types.Monsters;
using QuantumCore.API.Packets;
using QuantumCore.Game.World.Entities;
using QuantumCore.HeadlessClient;
using Xunit;

namespace E2E;

/// <summary>
/// Monster gold (economy review of #73): the kill drops gold on the ground and the pickup adds it to the player.
/// This class has its own server, where the dog is a king with gold: at the player's level a king always drops
/// gold (100%), in 25-35 piles.
/// </summary>
public sealed class MonsterGoldTests(TestServer server) : IClassFixture<TestServer>
{
    private const uint Gold = 1;
    private const int MaxHits = 300;

    [Fact]
    public async Task KillGoldMonster_DropsGoldPiles_PickupAddsThemAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var proto = server.Services.GetRequiredService<IMonsterManager>().GetMonster(TestServer.WildDog)!;
        proto.Rank = (byte)EMonsterLevel.KING;
        proto.MinGold = proto.MaxGold = 100;
        var (bot, _) = await server.EnterGameAsync("garimpeiro", "Garimpeiro", ct);
        await using var _ = bot;
        var player = server.Player("Garimpeiro");
        var dog = server.SpawnMonster(TestServer.WildDog, player.PositionX + 100, player.PositionY);
        await bot.WaitForAsync<SpawnCharacter>(s => s.Vid == dog.Vid, HeadlessClient.DefaultTimeout, ct);

        for (var (hits, damage) = (0, 0); damage < dog.Proto.Hp; hits++)
        {
            hits.Should().BeLessThan(MaxHits);
            damage += (await bot.AttackAsync(dog.Vid, ct)).Damage;
        }

        await bot.WaitForAsync<CharacterDead>(d => d.Vid == dog.Vid, HeadlessClient.DefaultTimeout, ct);
        var pile = await bot.WaitForAsync<GroundItemAdd>(g => g.ItemId == Gold, HeadlessClient.DefaultTimeout, ct);
        // The piles are announced by the tick of the kill. A chat line is no barrier for that (chat is handled off
        // the tick, S1-60: its answer could come back halfway through the piles); the answer to a TargetChange comes
        // from a later tick, after every pile.
        await bot.SendAsync(new TargetChange { TargetVid = dog.Vid }, ct);
        await bot.WaitForAsync<SetTarget>(t => t.TargetVid == dog.Vid, HeadlessClient.DefaultTimeout, ct);
        var piles = bot.PacketLog.Select(p => p.Packet).OfType<GroundItemAdd>().Count(g => g.ItemId == Gold);
        piles.Should().BeInRange(25, 35);

        // the piles spread up to ~640 units around the dog, the pickup reaches 300: stand on this one (the bot
        // does not move, so the tick does not write its position meanwhile)
        var entity = (PlayerEntity)player;
        await server.OnTheTickAsync(() =>
        {
            entity.PositionX = pile.PositionX;
            entity.PositionY = pile.PositionY;
        });
        var before = player.GetPoint(EPoint.GOLD);
        await bot.SendAsync(new ItemPickup { Vid = pile.Vid }, ct);
        await bot.WaitForAsync<GroundItemRemove>(g => g.Vid == pile.Vid, HeadlessClient.DefaultTimeout, ct);

        player.GetPoint(EPoint.GOLD).Should().BeGreaterThan(before);
    }
}
