using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using QuantumCore.API;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.API.Packets;
using QuantumCore.Game;
using QuantumCore.Game.PacketHandlers.Game;
using QuantumCore.Tests;

namespace Game.Tests;

/// <summary>
/// Allocation guard for a player's move (CLAUDE.md rule 5), the PlayerMove benchmark's loop without BenchmarkDotNet:
/// the move packet broadcast to everyone in view, then the tick that re-checks who is in view. What is left is the
/// CharacterMoveOut (40 B, shared by every player in view; the connection queues the object, so it is not reused).
/// </summary>
public class PlayerMoveAllocationTests
{
    private const int MOVES = 10_000;
    private const int BYTES_PER_MOVE = 64; // measured ~47: the packet and the players' periodic save

    [Fact]
    public void PlayerMoveAllocatesOnlyItsPacket()
    {
        using var world = new TickWorld(mobs: 0, players: 10);
        var handler = new CharacterMoveHandler(NullLogger<CharacterMoveHandler>.Instance);
        var mover = world.Connections[0];
        var move = new CharacterMove { MovementType = CharacterMovementType.MOVE, PositionY = 50000 };
        // the 18 minutes played raise the alignment, and each new tenth is a CharacterUpdate to the players in view;
        // at the limit it stays put and only the moves are counted
        foreach (var player in world.Players) player.Player.Alignment = AlignmentRules.Max;

        // not async: in Debug every async call allocates its state machine, which would count here
        void Move(int i)
        {
            move.PositionX = 50000 + (i & 1) * 10; // back and forth, well within the run speed
            var handled = handler.ExecuteAsync(new GamePacketContext<CharacterMove>(move, mover));
            if (!handled.IsCompletedSuccessfully) throw new InvalidOperationException("the move handler is synchronous");
            world.Tick(100);
        }

        for (var i = 0; i < 1000; i++) Move(i); // warm up: the JIT, and the lists grow to their size

        var seenBefore = world.Connections[1].Sent;
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < MOVES; i++) Move(i);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        (world.Connections[1].Sent - seenBefore).Should().Be(MOVES, "every move reaches the players in view");
        allocated.Should().BeLessThanOrEqualTo(MOVES * BYTES_PER_MOVE,
            $"{MOVES} moves allocated {allocated} B ({(double)allocated / MOVES:F1} B per move)");
    }
}
