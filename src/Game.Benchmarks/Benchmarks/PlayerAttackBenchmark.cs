using BenchmarkDotNet.Attributes;
using Microsoft.Extensions.Logging.Abstractions;
using QuantumCore.API;
using QuantumCore.API.Packets;
using QuantumCore.Game.PacketHandlers.Game;
using QuantumCore.Game.World.Entities;
using QuantumCore.Tests;

namespace Game.Benchmarks.Benchmarks;

/// <summary>
/// A player hitting a monster among <see cref="_playerAmount"/> others, then the tick: the hit (damage, the
/// DamageInfo and the broadcast to everyone in view) as the connection's thread ran it before S1-60 step 2
/// (<see cref="Player_Attack_Direct"/>), and through the player's queue for the tick, as it runs now.
/// </summary>
[MemoryDiagnoser]
#pragma warning disable CA1063 // implement IDisposable correctly - not requried here
public class PlayerAttackBenchmark : IDisposable
{
    [Params(10, 50)] public int _playerAmount;

    private TickWorld _world = null!;
    private AttackHandler _handler = null!;
    private IGameConnection _attacker = null!;
    private Attack _attack = null!;

    [GlobalSetup]
    public void GlobalSetup()
    {
        _world = new TickWorld(mobs: 1, players: _playerAmount, unpacedAttacks: true); // hits in a loop: none refused
        var mob = _world.AnyMonster;
        mob.Health = long.MaxValue / 2; // never dies
        // within the reach of a hit (S2-04): the monsters spawn up to 500 units from the players
        ((Entity)mob).PositionX = _world.Players[0].PositionX;
        ((Entity)mob).PositionY = _world.Players[0].PositionY;
        foreach (var p in _world.Players) p.Health = int.MaxValue; // nor do the players it hits back
        _handler = new AttackHandler(NullLogger<AttackHandler>.Instance, null!); // a monster: no PvP check
        _attacker = _world.Connections[0];
        _attack = new Attack { Vid = mob.Vid };
    }

    [Benchmark(Baseline = true)]
    public void Player_Attack_Direct()
    {
#pragma warning disable VSTHRD002, VSTHRD110 // the handler completes synchronously
        _handler.ExecuteAsync(new GamePacketContext<Attack>(_attack, _attacker));
#pragma warning restore VSTHRD002, VSTHRD110
        _world.Tick(0);
    }

    [Benchmark]
    public void Player_Attack_Tick()
    {
        _world.Players[0].QueueForTheTick(new PlayerInbox.Item(_attack, 0, 0));
        _world.Tick(0);
    }

    public void Dispose() => _world.Dispose();
}
