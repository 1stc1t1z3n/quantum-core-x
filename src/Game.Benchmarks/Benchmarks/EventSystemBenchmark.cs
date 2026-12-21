using BenchmarkDotNet.Attributes;
using QuantumCore.API.Core.Timekeeping;
using QuantumCore.Core.Event;

namespace Game.Benchmarks.Benchmarks;

/// <summary>
/// S1-148: one tick of the <see cref="EventSystem"/> with the timed events of a server (pings, affects, ground items,
/// respawns) pending. 1000 is a busy server; 20 000 is every monster group of all the maps dead at once.
/// </summary>
[MemoryDiagnoser]
public class EventSystemBenchmark
{
    [Params(1000, 20000)] public int _events;

    /// <summary>1: one event in a hundred runs on each tick (every second at 100 Hz); 0: they all wait</summary>
    [Params(0, 1)] public int _duePercent;

    private readonly EventSystem _system = new();
    private TickContext _tick;

    [GlobalSetup]
    public void GlobalSetup()
    {
        var clock = new ServerClock(TimeProvider.System);
        _tick = new TickContext(clock, TimeSpan.FromMilliseconds(10), clock.Now);
        var again = _duePercent == 0 ? TimeSpan.FromDays(10_000) : TimeSpan.FromSeconds(1);
        for (var i = 0; i < _events; i++)
        {
            _system.EnqueueEvent(() => again, _duePercent == 0 ? again : TimeSpan.FromMilliseconds(10 * (1 + i % 100)));
        }
    }

    [Benchmark]
    public void Events_Tick() => _system.Update(_tick);
}
