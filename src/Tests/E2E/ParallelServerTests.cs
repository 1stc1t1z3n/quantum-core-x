using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using QuantumCore.API.Game.World;
using Xunit;

namespace E2E;

/// <summary>Two servers in the same process at the same time do not share ports, database or world</summary>
public sealed class ParallelServerTests
{
    [Fact]
    public async Task TwoServers_SameAccountAndCharacterAtTheSameTime_StayIsolatedAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var first = new TestServer();
        await using var second = new TestServer();
        await Task.WhenAll(first.InitializeAsync().AsTask(), second.InitializeAsync().AsTask());

        // same account and character name on both: would clash if anything were shared
        var logins = await Task.WhenAll(
            first.EnterNewCharacterAsync("gemeo", "Gemeo", ct),
            second.EnterNewCharacterAsync("gemeo", "Gemeo", ct));
        await using var firstBot = logins[0].Bot;
        await using var secondBot = logins[1].Bot;

        first.Game.Port.Should().NotBe(second.Game.Port);
        foreach (var server in new[] { first, second })
        {
            var players = server.Services.GetRequiredService<IWorld>().GetPlayers();
            players.Should().ContainSingle().Which.Name.Should().Be("Gemeo");
        }

        // both databases handed out the first free PID after the seeded Admin
        logins[0].Character.Id.Should().Be(2);
        logins[1].Character.Id.Should().Be(2);
    }
}
