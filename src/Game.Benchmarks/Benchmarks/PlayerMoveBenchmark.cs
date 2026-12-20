using BenchmarkDotNet.Attributes;
using Microsoft.Extensions.Logging.Abstractions;
using QuantumCore.API;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.API.Packets;
using QuantumCore.Game.PacketHandlers.Game;
using QuantumCore.Tests;

namespace Game.Benchmarks.Benchmarks;

/// <summary>
/// A player walking among <see cref="_playerAmount"/> others: the move packet (validation, broadcast to everyone in
/// view) and the tick that follows it (Map.Update re-checks who is in view of the player that moved).
/// </summary>
[MemoryDiagnoser]
#pragma warning disable CA1063 // implement IDisposable correctly - not requried here
public class PlayerMoveBenchmark : IDisposable
{
    [Params(10, 50)] public int _playerAmount;

    private TickWorld _world = null!;
    private CharacterMoveHandler _handler = null!;
    private IGameConnection _mover = null!;
    private CharacterMove _move = null!;
    private int _step;

    [GlobalSetup]
    public void GlobalSetup()
    {
        _world = new TickWorld(mobs: 0, players: _playerAmount);
        _handler = new CharacterMoveHandler(NullLogger<CharacterMoveHandler>.Instance);
        _mover = _world.Connections[0];
        _move = new CharacterMove { MovementType = CharacterMovementType.MOVE };
    }

    [Benchmark]
    public void Player_Move()
    {
        // 10 units back and forth every 100 ms: well within the run speed, so the validator accepts every step
        _step ^= 1;
        _move.PositionX = 50000 + _step * 10;
        _move.PositionY = 50000;
#pragma warning disable VSTHRD002, VSTHRD110 // the handler completes synchronously
        _handler.ExecuteAsync(new GamePacketContext<CharacterMove>(_move, _mover));
#pragma warning restore VSTHRD002, VSTHRD110
        _world.Tick(100);
    }

    public void Dispose() => _world.Dispose();
}
