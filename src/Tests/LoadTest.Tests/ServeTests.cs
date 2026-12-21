using System.Net;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using QuantumCore.API;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.API.Packets;
using QuantumCore.API.Packets.Shop;
using QuantumCore.LoadTest;
using Xunit;
using Client = QuantumCore.HeadlessClient.HeadlessClient;

namespace LoadTest.Tests;

public class ServeTests
{
    /// <summary>
    /// The "serve" child waited for the exact text of a log line; when the line changed, every run timed out after a
    /// minute. Now it waits for IServerBase.Listening: it starts whatever the logs say, and a bot finds the dogs of
    /// regen.txt and the shop every dog opens (S2-29).
    /// </summary>
    [Fact]
    public async Task StartAsync_ListensAndABotFindsTheDogsAndTheShopAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var o = Options.Parse(["--bots", "1", "--monsters", "3", "--port", "0", "--game-port", "0"]);
        // another server of this process first, as another test may start: its click event made the dog's click a
        // choice of two, with no shop, whichever test ran first
        await Serve.StopAsync(await Serve.StartAsync(o).WaitAsync(TimeSpan.FromSeconds(50), ct));
        var server = await Serve.StartAsync(o).WaitAsync(TimeSpan.FromSeconds(50), ct);
        try
        {
            await using var bot = await Client.ConnectAsync(new IPEndPoint(IPAddress.Loopback, server.AuthPort),
                new IPEndPoint(IPAddress.Loopback, server.GamePort), o.Prefix + "0", o.Password,
                cancellationToken: ct);
            await bot.CreateOrSelectCharacterAsync("Lt0", EPlayerClassGendered.WARRIOR_MALE, ct);
            await bot.EnterGameAsync(ct);

            var dog = await bot.WaitForAsync<SpawnCharacter>(s => s.CharacterType == EEntityType.MONSTER,
                Client.DefaultTimeout, ct);
            // the shop opens from 1000 units at most, and the dogs spawn up to 1500 from the start
            await bot.MoveToAsync(dog.PositionX + 100, dog.PositionY, ct);
            // Both run on the tick, in order, but the move only changes the position in the map's update, after the
            // queues are drained: a click drained in the same tick as the move still sees the player at the start, and
            // the shop stays shut. The server says when it has the bot there.
            var game = server.Host.Services.GetRequiredService<IGameServer>();
            using var arrived = CancellationTokenSource.CreateLinkedTokenSource(ct);
            arrived.CancelAfter(Client.DefaultTimeout);
            while (!game.Connections.Any(c => c.Player is { Name: "Lt0" } p &&
                                             p.PositionX == dog.PositionX + 100 && p.PositionY == dog.PositionY))
            {
                await Task.Delay(10, arrived.Token);
            }

            await bot.SendAsync(new ClickNpc { Vid = dog.Vid }, ct);
            var open = await bot.WaitForAsync<ShopOpen>(s => s.Vid == dog.Vid, Client.DefaultTimeout, ct);
            var offer = open.Items.First(i => i is { ItemId: not 0 });
            offer.ItemId.Should().Be(Serve.Sword);

            await bot.SendAsync(new ShopBuy { Position = offer.Position, Count = 1 }, ct);
            await bot.WaitForAsync<SetItem>(i => i.ItemId == Serve.Sword, Client.DefaultTimeout, ct);
        }
        finally
        {
            await Serve.StopAsync(server);
        }
    }

    /// <summary>
    /// A bot kills a dog with no hit left unanswered (S2-29): every hit waits HeadlessClient.AttackInterval (the
    /// server's IsSpeedHack refuses one under 294 ms, which a hit sent on the DamageInfo is on localhost), the first
    /// waits until the bot has run to the dog, and the CharacterDead of the last is read before another hit goes out.
    /// </summary>
    [Fact]
    public async Task FightAsync_KillsADogWithNoUnansweredHitAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var o = Options.Parse(["--bots", "1", "--monsters", "1", "--port", "0", "--game-port", "0"]);
        var server = await Serve.StartAsync(o).WaitAsync(TimeSpan.FromSeconds(50), ct);
        try
        {
            await using var client = await Client.ConnectAsync(new IPEndPoint(IPAddress.Loopback, server.AuthPort),
                new IPEndPoint(IPAddress.Loopback, server.GamePort), o.Prefix + "0", o.Password,
                cancellationToken: ct);
            var character = await client.CreateOrSelectCharacterAsync("Lt0", EPlayerClassGendered.WARRIOR_MALE, ct);
            await client.EnterGameAsync(ct);
            var dog = await client.WaitForAsync<SpawnCharacter>(s => s.CharacterType == EEntityType.MONSTER,
                Client.DefaultTimeout, ct);

            var bot = new LoadRun.Bot(0) { Client = client, Position = (character.PositionX, character.PositionY) };
            for (var fight = 0; fight < 5 && bot.Kills == 0; fight++)
            {
                bot.Monsters[dog.Vid] = (dog.PositionX, dog.PositionY);
                await LoadRun.FightAsync(bot, new Random(0), ct);
            }

            bot.Kills.Should().Be(1, $"hits {bot.Hits}, misses {bot.Misses}, fights {bot.Fights}");
            bot.Misses.Should().Be(0, "every hit at the player's pace gets its DamageInfo");
        }
        finally
        {
            await Serve.StopAsync(server);
        }
    }
}
