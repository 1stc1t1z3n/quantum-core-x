using BenchmarkDotNet.Attributes;
using QuantumCore.API.Game.World;
using QuantumCore.Tests;

namespace Game.Benchmarks.Benchmarks;

/// <summary>
/// S2-02: finding an entity by its VID on the fullest real map (4000 monsters), as each attack and target packet does.
/// </summary>
[MemoryDiagnoser]
#pragma warning disable CA1063 // implement IDisposable correctly - not requried here
public class GetEntityBenchmark : IDisposable
{
    [Params(4000)] public int _mobAmount;

    private TickWorld _world = null!;
    private IMap _map = null!;
    private uint _middle;

    [GlobalSetup]
    public void GlobalSetup()
    {
        _world = new TickWorld(_mobAmount, players: 1, spreadMobs: true);
        _map = _world.Players[0].Map!;
        _middle = _world.Monsters[_mobAmount / 2].Vid;
    }

    [Benchmark]
    public IEntity? GetEntity_Middle() => _map.GetEntity(_middle);

    [Benchmark]
    public IEntity? GetEntity_Unknown() => _map.GetEntity(uint.MaxValue);

    public void Dispose() => _world.Dispose();
}
