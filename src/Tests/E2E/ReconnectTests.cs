using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using QuantumCore.API;
using QuantumCore.API.Packets;
using QuantumCore.Game;
using QuantumCore.HeadlessClient;
using Xunit;

namespace E2E;

public sealed class ReconnectTests(TestServer server) : IClassFixture<TestServer>
{
    [Fact]
    public async Task Reconnect_KeepsPositionAndInventoryAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        const int x = TestServer.StartX + 1500, y = TestServer.StartY - 1200;
        var (bot, character) = await server.EnterGameAsync("regresso", "Regresso", ct);
        SetItem slot;
        Guid accountId;
        await using (bot)
        {
            var player = server.Player("Regresso");
            accountId = player.Player.AccountId;
            await server.GiveItemAsync(player, TestServer.Sword);
            slot = await bot.WaitForAsync<SetItem>(i => i.ItemId == TestServer.Sword, HeadlessClient.DefaultTimeout,
                ct);
            await bot.MoveToAsync(x, y, ct);
            await TestServer.WaitUntilAsync(() => Task.FromResult(player.PositionX == x && player.PositionY == y),
                "the server moved Regresso", ct);
        }

        // The logout (GameConnection.OnCloseAsync) takes the player out of the world, saves it and only then
        // deletes the session token; until then the auth answers ALREADY.
        await TestServer.WaitUntilAsync(async () =>
        {
            using var scope = server.Services.CreateScope();
            var saved = await scope.ServiceProvider.GetRequiredService<IPlayerManager>()
                .GetPlayerAsync(character.Id);
            var session = await server.Services.GetRequiredService<ICacheManager>().Shared
                .ExistsAsync($"account:token:{accountId}");
            return server.World.GetPlayer("Regresso") is null && saved?.PositionX == x && saved.PositionY == y &&
                   session == 0;
        }, "the logout of Regresso was saved and its session ended", ct);

        var (again, selected) = await server.EnterGameAsync("regresso", "Regresso", ct);
        await using var _ = again;

        selected.Id.Should().Be(character.Id);
        selected.PositionX.Should().Be(x);
        selected.PositionY.Should().Be(y);
        var details = await again.WaitForAsync<CharacterDetails>(null, HeadlessClient.DefaultTimeout, ct);
        details.PositionX.Should().Be(x);
        details.PositionY.Should().Be(y);

        var item = await again.WaitForAsync<SetItem>(i => i.ItemId == TestServer.Sword,
            HeadlessClient.DefaultTimeout, ct);
        item.Window.Should().Be(slot.Window);
        item.Position.Should().Be(slot.Position);
        server.Player("Regresso").GetItem(slot.Window, slot.Position)!.ItemId.Should().Be(TestServer.Sword);
    }
}
