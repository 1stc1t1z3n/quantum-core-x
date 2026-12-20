using BenchmarkDotNet.Attributes;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.Tests;

namespace Game.Benchmarks.Benchmarks;

/// <summary>
/// The review of #93: each player's tick reads GetPoint(MAX_HP) and GetPoint(MAX_SP) for the regeneration, an
/// array read and a walk over the affects each. MaxHpSp is that part alone, for every player; World_Tick the tick
/// it is part of. Their ratio is its share of the tick.
/// </summary>
[MemoryDiagnoser]
#pragma warning disable CA1063 // implement IDisposable correctly - not requried here
public class RegenGetPointBenchmark : IDisposable
{
    [Params(100)] public int _mobAmount;

    [Params(10, 100)] public int _playerAmount;

    [Params(0, 20)] public int _affectsPerPlayer;

    private TickWorld _world = null!;

    [GlobalSetup]
    public void GlobalSetup() => _world = new TickWorld(_mobAmount, _playerAmount, _affectsPerPlayer);

    [Benchmark]
    public void World_Tick() => _world.Tick();

    [Benchmark]
    public long MaxHpSp()
    {
        long sum = 0;
        foreach (var player in _world.Players)
        {
            sum += player.GetPoint(EPoint.MAX_HP) + player.GetPoint(EPoint.MAX_SP);
        }

        return sum;
    }

    public void Dispose() => _world.Dispose();
}
