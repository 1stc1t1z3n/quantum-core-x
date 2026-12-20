using System.Net;
using AwesomeAssertions;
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
}
