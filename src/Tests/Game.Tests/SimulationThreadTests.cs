using AwesomeAssertions;
using QuantumCore.Game;
using QuantumCore.Tests;

namespace Game.Tests;

/// <summary>
/// S1-60 step 3: <see cref="SimulationThread.RunAsync"/>, which runs the rest of the packets (items, chat, commands,
/// the entry into the game) and the logout on the tick: their synchronous parts there, their awaits off it.
/// </summary>
public class SimulationThreadTests
{
    /// <summary>A tick on a thread of its own, as GameServer.RunTicks: it runs what is posted until disposed</summary>
    private sealed class Tick : IDisposable
    {
        private readonly Thread _thread;
        private volatile bool _done;
        private readonly ManualResetEventSlim _entered = new();
        public SimulationThread Simulation { get; } = new();
        public int ThreadId { get; private set; }

        public Tick()
        {
            _thread = new Thread(() =>
            {
                ThreadId = Environment.CurrentManagedThreadId;
                Simulation.Enter();
                _entered.Set();
                try
                {
                    while (!_done)
                    {
                        while (Simulation.Posted.TryDequeue(out var action)) action();
                        Thread.Sleep(1);
                    }
                }
                finally
                {
                    Simulation.Exit();
                }
            }) { IsBackground = true };
            _thread.Start();
            _entered.Wait();
        }

        public void Stop()
        {
            _done = true;
            _thread.Join(TimeSpan.FromSeconds(10)).Should().BeTrue();
        }

        public void Dispose()
        {
            if (!_done) Stop();
            _entered.Dispose();
        }
    }

    [Fact]
    public async Task TheWork_RunsOnTheTick_BeforeAndAfterEachAwait()
    {
        using var tick = new Tick();
        var threads = new List<int>();

        await tick.Simulation.RunAsync(async () =>
        {
            threads.Add(Environment.CurrentManagedThreadId);
            await Task.Delay(5, TestContext.Current.CancellationToken); // completes on a timer thread
            threads.Add(Environment.CurrentManagedThreadId);
            await Task.Yield();
            threads.Add(Environment.CurrentManagedThreadId);
        }).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        threads.Should().Equal(tick.ThreadId, tick.ThreadId, tick.ThreadId);
    }

    [Fact]
    public async Task WorkStartedOnTheTick_RunsThereAtOnce()
    {
        using var tick = new Tick();
        var ran = new TaskCompletionSource<(bool Inline, int Thread)>(TaskCreationOptions.RunContinuationsAsynchronously);

        tick.Simulation.Posted.Enqueue(() =>
        {
            var inline = false;
            _ = tick.Simulation.RunAsync(() =>
            {
                inline = true;
                return Task.CompletedTask;
            });
            ran.SetResult((inline, Environment.CurrentManagedThreadId));
        });

        var (inline, thread) = await ran.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        inline.Should().BeTrue("a logout from a command on the tick does not wait for the next tick");
        thread.Should().Be(tick.ThreadId);
    }

    [Fact]
    public async Task WithNoTick_TheWorkRunsWhereItIsCalled()
    {
        var simulation = new SimulationThread();
        var thread = 0;

        await simulation.RunAsync(() =>
        {
            thread = Environment.CurrentManagedThreadId;
            return Task.CompletedTask;
        });

        thread.Should().Be(Environment.CurrentManagedThreadId);
    }

    [Fact]
    public async Task AFailure_ReachesTheCaller()
    {
        using var tick = new Tick();

        var sync = () => tick.Simulation.RunAsync(() => throw new InvalidOperationException("sync"));
        var async = () => tick.Simulation.RunAsync(async () =>
        {
            await Task.Yield();
            throw new InvalidOperationException("async");
        });

        await sync.Should().ThrowAsync<InvalidOperationException>().WithMessage("sync");
        await async.Should().ThrowAsync<InvalidOperationException>().WithMessage("async");
    }

    [Fact]
    public async Task WorkLeftWhenTheTickStops_StillEnds()
    {
        var simulation = new SimulationThread();
        var entered = new Thread(simulation.Enter); // a tick that never drains
        entered.Start();
        entered.Join();

        var work = simulation.RunAsync(() => Task.CompletedTask);
        work.IsCompleted.Should().BeFalse("it waits for the tick");
        simulation.Exit();

        await work.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }

#if DEBUG
    [Fact]
    public void TheDebugCheck_CatchesAnotherThreadWhileTheTickRuns()
    {
        using var tick = new Tick();

        var offTheTick = () => tick.Simulation.AssertTick("Health");
        offTheTick.Should().Throw<InvalidOperationException>().WithMessage("Health ran on thread *");
        tick.Simulation.FailedChecks.Should().ContainSingle("kept for the tests, whatever the caller does with the throw")
            .Which.Should().StartWith("Health ran on thread ");

        tick.Stop();
        offTheTick.Should().NotThrow("no tick runs: tests and tools call the world directly");
    }

    [Fact]
    public void AnEntityInTheWorld_MovedOffTheTick_FailsTheDebugCheck()
    {
        using var world = new TickWorld(mobs: 1, players: 1);
        var simulation = world.Get<SimulationThread>();
        var player = world.Players[0];
        var entered = new Thread(simulation.Enter); // the tick is another thread
        entered.Start();
        entered.Join();
        try
        {
            ((Action)(() => player.PositionX += 100)).Should().Throw<InvalidOperationException>()
                .WithMessage("PositionX ran on thread *");
            ((Action)(() => player.Goto(player.PositionX + 500, player.PositionY, default)))
                .Should().Throw<InvalidOperationException>().WithMessage("Goto ran on thread *");
            ((Action)(() => player.Mana = 1)).Should().Throw<InvalidOperationException>()
                .WithMessage("Mana ran on thread *");
            ((Action)player.Stop).Should().Throw<InvalidOperationException>().WithMessage("Stop ran on thread *");
        }
        finally
        {
            simulation.Exit();
        }

        player.PositionX += 100; // no tick runs: allowed
    }
#endif
}
