using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QuantumCore.API.Game.World;
using QuantumCore.Auth.Persistence;
using QuantumCore.Game.Persistence;
using Xunit;

namespace E2E;

public sealed class LoginTests(TestServer server) : IClassFixture<TestServer>
{
    [Fact]
    public async Task FullLogin_NewCharacterIsInWorldAndDatabaseAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        TestContext.Current.TestOutputHelper?.WriteLine($"server started in {server.StartupTime.TotalMilliseconds:0} ms");

        var (bot, character) = await server.EnterNewCharacterAsync("lusitano", "Viriato", ct);
        await using var _ = bot;

        // PID 1 is the seeded GM "Admin"; the bot must be a normal player
        character.Id.Should().BeGreaterThan(1);

        var world = server.Services.GetRequiredService<IWorld>();
        var player = world.GetPlayerByPid(character.Id);
        player.Should().NotBeNull();
        player.Name.Should().Be("Viriato");
        // the entity joins the map itself on the next tick (Map._pendingSpawns), so check where it spawns
        world.GetMapAt((uint)player.PositionX, (uint)player.PositionY)!.Name.Should().Be(TestServer.MapName);

        using var scope = server.Services.CreateScope();
        var account = await scope.ServiceProvider.GetRequiredService<IAccountManager>().FindByNameAsync("lusitano");
        var row = await scope.ServiceProvider.GetRequiredService<GameDbContext>().Players.AsNoTracking()
            .SingleAsync(p => p.Id == character.Id, ct);
        row.Name.Should().Be("Viriato");
        row.AccountId.Should().Be(account!.Id);
    }
}
