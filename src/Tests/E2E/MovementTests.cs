using AwesomeAssertions;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.API.Packets;
using QuantumCore.HeadlessClient;
using Xunit;

namespace E2E;

public sealed class MovementTests(TestServer server) : IClassFixture<TestServer>
{
    [Fact]
    public async Task Move_ReachesNearbyPlayerAndServerPositionAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (walker, _) = await server.EnterGameAsync("andarilho", "Andarilho", ct);
        await using var _ = walker;
        var (watcher, _) = await server.EnterGameAsync("vigia", "Vigia", ct);
        await using var __ = watcher;

        // both spawn at the SHINSOO start, so they see each other
        await walker.WaitForAsync<CharacterInfo>(c => c.Name == "Vigia", HeadlessClient.DefaultTimeout, ct);
        var mover = server.Player("Andarilho");
        const int x = TestServer.StartX + 600, y = TestServer.StartY + 400;

        await walker.MoveToAsync(x, y, ct);

        var move = await watcher.WaitForAsync<CharacterMoveOut>(m => m.Vid == mover.Vid,
            HeadlessClient.DefaultTimeout, ct);
        move.MovementType.Should().Be(CharacterMovementType.MOVE);
        move.PositionX.Should().Be(x);
        move.PositionY.Should().Be(y);

        // the move ends on a tick (no animation data, so it takes no time)
        await TestServer.WaitUntilAsync(() => Task.FromResult(mover.PositionX == x && mover.PositionY == y),
            "the server moved Andarilho", ct);
    }
}
