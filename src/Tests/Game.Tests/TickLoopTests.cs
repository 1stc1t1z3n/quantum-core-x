using System.Diagnostics;
using AwesomeAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using QuantumCore.Game;
using Xunit;

namespace Game.Tests;

public class TickLoopTests
{
    private static readonly TimeSpan Period = TimeSpan.FromMilliseconds(10);
    private static readonly TimeSpan MaxDelta = TimeSpan.FromMilliseconds(500);

    private readonly FakeTimeProvider _time = new();
    private readonly List<(double At, double Delta)> _ticks = [];

    /// <summary>Runs the loop until <paramref name="count"/> ticks ran; times in ms since the start</summary>
    private void Run(int count, TimeSpan overSleep, Func<int, TimeSpan>? work = null)
    {
        var start = _time.GetTimestamp();
        using var cts = new CancellationTokenSource();
        var loop = new TickLoop(_time, Period, MaxDelta, d => _time.Advance(d + overSleep));
        loop.Run(delta =>
        {
            _ticks.Add((_time.GetElapsedTime(start).TotalMilliseconds, delta.TotalMilliseconds));
            _time.Advance(work?.Invoke(_ticks.Count - 1) ?? TimeSpan.Zero);
            if (_ticks.Count == count) cts.Cancel();
        }, cts.Token);
    }

    [Fact]
    public void Run_WakingUpLate_DoesNotDrift()
    {
        // every sleep ends 3 ms late and every tick takes 2 ms: the deadlines stay on the 10 ms grid
        Run(100, TimeSpan.FromMilliseconds(3), _ => TimeSpan.FromMilliseconds(2));

        _ticks[0].Should().Be((0, 10));
        for (var k = 1; k < _ticks.Count; k++) _ticks[k].Should().Be((k * 10 + 3, 10), "tick {0}", k);
    }

    [Fact]
    public void Run_SlowTick_RunsOnceWithTheMissedTimeAndNoBurst()
    {
        // tick 2 takes 35 ms: slots 3 and 4 are missed, tick 3 runs once at 55 ms with 30 ms of game time, and the
        // next one waits for the 60 ms deadline instead of catching up
        Run(6, TimeSpan.Zero, k => k == 2 ? TimeSpan.FromMilliseconds(35) : TimeSpan.Zero);

        _ticks.Should().Equal((0, 10), (10, 10), (20, 10), (55, 30), (60, 10), (70, 10));
    }

    [Fact]
    public void Run_LongStall_ClampsTheDelta()
    {
        Run(3, TimeSpan.Zero, k => k == 0 ? TimeSpan.FromSeconds(2) : TimeSpan.Zero);

        _ticks.Should().Equal((0, 10), (2000, 500), (2010, 10));
    }

    [Fact]
    public void TickSleeper_TheTimerFails_WarnsOnceWithTheErrorAndSleepsWithoutIt()
    {
        // S1-65: it tried (and failed) the timer again before the Thread.Sleep of every tick
        Assert.SkipUnless(OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17134), "the timer is Windows'");
        var log = Substitute.For<ILogger>();
#pragma warning disable CA2000 // the sleeper's
        var notATimer = new EventWaitHandle(false, EventResetMode.ManualReset).SafeWaitHandle;
#pragma warning restore CA2000
        using var sleeper = new TickSleeper(log, notATimer);
        sleeper.HighResolution.Should().BeTrue();

        var started = Stopwatch.GetTimestamp();
        for (var i = 0; i < 5; i++) sleeper.Sleep(TimeSpan.FromMilliseconds(10));

        Stopwatch.GetElapsedTime(started).Should().BeGreaterThan(TimeSpan.FromMilliseconds(40), "it still sleeps");
        sleeper.HighResolution.Should().BeFalse();
        log.ReceivedCalls().Where(c => c.GetMethodInfo().Name == nameof(ILogger.Log)).Should().ContainSingle()
            .Which.GetArguments()[2]!.ToString().Should().Contain("Win32 error 6", "ERROR_INVALID_HANDLE");
    }

    [Fact]
    public void Run_Cancelled_ReturnsWithoutTicking()
    {
        var loop = new TickLoop(_time, Period, MaxDelta, _ => throw new InvalidOperationException());

        loop.Run(_ => throw new InvalidOperationException(), new CancellationToken(true));
    }
}
