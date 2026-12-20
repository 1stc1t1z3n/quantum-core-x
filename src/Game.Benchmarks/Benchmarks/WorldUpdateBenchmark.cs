using BenchmarkDotNet.Attributes;
using QuantumCore.Tests;

namespace Game.Benchmarks.Benchmarks;

[MemoryDiagnoser]
// no job attribute: the command line picks it (--job short), otherwise BenchmarkDotNet's default job
#pragma warning disable CA1063 // implement IDisposable correctly - not requried here
public class WorldUpdateBenchmark : IDisposable
{
    [Params(0, 100, 1000)] public int _mobAmount;

    [Params(0, 1, 10)] public int _playerAmount;

    private TickWorld _world = null!;

    [GlobalSetup]
    public void GlobalSetup() => _world = new TickWorld(_mobAmount, _playerAmount);

    [Benchmark]
    public void World_Tick() => _world.Tick();

    public void Dispose() => _world.Dispose();
}
