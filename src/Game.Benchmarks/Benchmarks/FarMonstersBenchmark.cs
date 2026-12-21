using BenchmarkDotNet.Attributes;
using QuantumCore.Tests;

namespace Game.Benchmarks.Benchmarks;

/// <summary>
/// S2-02: one tick at the server's 100 Hz with 10 players together and the monsters all over the map, so almost none
/// has a player near. 4000 is the fullest real map; 70 000 is one process with every map; 0 is what the players cost.
/// </summary>
[MemoryDiagnoser]
#pragma warning disable CA1063 // implement IDisposable correctly - not requried here
public class FarMonstersBenchmark : IDisposable
{
    [Params(0, 4000, 70000)] public int _mobAmount;

    private TickWorld _world = null!;

    [GlobalSetup]
    public void GlobalSetup()
    {
        _world = new TickWorld(_mobAmount, players: 10, spreadMobs: true);
        // the first random steps come after 10-20 s: past them, the share of monsters walking is the steady one
        for (var i = 0; i < 4000; i++) _world.Tick(10);
        var near = _world.Monsters.Count(m => m.NearbyEntities.Count > 0);
        Console.WriteLine($"// {near} of {_mobAmount} monsters with a player near, {_world.LoggedErrors} errors logged");
    }

    [Benchmark]
    public void FarMonsters_Tick() => _world.Tick(10);

    public void Dispose() => _world.Dispose();
}
