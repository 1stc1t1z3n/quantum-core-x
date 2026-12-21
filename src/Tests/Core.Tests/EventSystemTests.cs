using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using QuantumCore.API.Core.Timekeeping;
using QuantumCore.Core.Event;
using Xunit;

namespace Core.Tests;

/// <summary>Each event on its own: what one callback does or throws does not reach the others of the tick</summary>
public class EventSystemTests
{
    private static readonly TimeSpan Due = TimeSpan.FromMilliseconds(10);
    private static readonly TimeSpan Never = TimeSpan.Zero;
    private readonly ErrorLog _log = new();
    private readonly EventSystem _events;
    private readonly ServerClock _clock = new(new FakeTimeProvider());

    public EventSystemTests()
    {
        _events = new ServiceCollection().AddSingleton<ILogger<EventSystem>>(_log).AddSingleton<EventSystem>()
            .BuildServiceProvider().GetRequiredService<EventSystem>();
    }

    [Fact]
    public void ACallbackThatThrows_LosesOnlyItself_AndRunsOnce()
    {
        int broken = 0, before = 0, after = 0;
        _events.EnqueueEvent(() => Count(ref before, Due), Due);
        _events.EnqueueEvent(() =>
        {
            broken++;
            throw new InvalidOperationException("broken");
        }, Due);
        _events.EnqueueEvent(() => Count(ref after, Due), Due);

        for (var i = 0; i < 3; i++) Tick();

        (before, broken, after).Should().Be((3, 1, 3));
        _events.Count.Should().Be(2, "the one that failed is out");
        _log.Errors.Should().ContainSingle().Which.Should().Contain(nameof(ACallbackThatThrows_LosesOnlyItself_AndRunsOnce));
    }

    [Fact]
    public void ACallbackThatThrows_WithARetry_RunsAgainAfterIt_AndIsLoggedOnceASecond()
    {
        var runs = 0;
        _events.EnqueueEvent(() => ++runs < 6 ? throw new InvalidOperationException("broken") : Due, Due,
            retryAfter: 2 * Due);

        Tick();
        runs.Should().Be(1);
        Tick();
        runs.Should().Be(1, "not on every tick");
        for (var i = 0; i < 9; i++) Tick();
        runs.Should().Be(6);
        Tick();
        runs.Should().Be(7, "it works again, at its own pace");
        _log.Errors.Should().ContainSingle("the five failures took far less than a second");
    }

    [Fact]
    public void ACallbackThatFailsAllTheTime_DoesNotHideTheErrorOfAnother()
    {
        _events.EnqueueEvent(() => throw new InvalidOperationException("always"), Due, retryAfter: Due);
        _events.EnqueueEvent(() => throw new InvalidOperationException("once"), 3 * Due);

        for (var i = 0; i < 5; i++) Tick();

        _log.Errors.Should().HaveCount(2);
    }

    [Fact]
    public void Update_AllocatesNothing()
    {
        for (var i = 0; i < 100; i++) _events.EnqueueEvent(() => Due, Due);
        Tick(); // JIT, and the list of the due ones at its size
        var ctx = new TickContext(_clock, Due, _clock.Now);
        var before = GC.GetAllocatedBytesForCurrentThread();

        for (var i = 0; i < 100; i++) _events.Update(ctx);

        (GC.GetAllocatedBytesForCurrentThread() - before).Should().Be(0);
    }

    [Fact]
    public void ACallbackThatEnqueues_LosesNothing_AndTheNewOneCountsFromTheNextTick()
    {
        int outer = 0, inner = 0, after = 0;
        _events.EnqueueEvent(() =>
        {
            _events.EnqueueEvent(() => Count(ref inner, Never), Due);
            return Count(ref outer, Never);
        }, Due);
        _events.EnqueueEvent(() => Count(ref after, Never), Due);

        Tick();
        (outer, inner, after).Should().Be((1, 0, 1));
        Tick();
        (outer, inner, after).Should().Be((1, 1, 1));
        _events.Count.Should().Be(0);
    }

    [Fact]
    public void ACallbackThatCancelsItself_DoesNotRunAgain_WhateverItReturns()
    {
        long id = 0;
        var runs = 0;
        id = _events.EnqueueEvent(() =>
        {
            _events.CancelEvent(id);
            return Count(ref runs, Due);
        }, Due);

        for (var i = 0; i < 3; i++) Tick();

        runs.Should().Be(1);
        _events.Count.Should().Be(0);
        _events.Remaining(id).Should().BeNull();
    }

    [Fact]
    public void ACallbackThatCancelsAnotherDueInTheSameTick_StopsIt()
    {
        long second = 0;
        int first = 0, cancelled = 0, third = 0;
        _events.EnqueueEvent(() =>
        {
            _events.CancelEvent(second);
            return Count(ref first, Never);
        }, Due);
        second = _events.EnqueueEvent(() => Count(ref cancelled, Due), Due);
        _events.EnqueueEvent(() => Count(ref third, Never), Due);

        for (var i = 0; i < 3; i++) Tick();

        (first, cancelled, third).Should().Be((1, 0, 1));
        _events.Count.Should().Be(0);
    }

    [Fact]
    public async Task ACallbackThatWaitsForAThreadThatEnqueues_DoesNotDeadlockAsync()
    {
        // a connection schedules and cancels its ping on its own threads, under its own lock: no callback may run
        // while the system holds its lock, or the two can wait for each other
        var enqueued = false;
        _events.EnqueueEvent(() =>
        {
            var other = new Thread(() => _events.EnqueueEvent(() => Never, Due));
            other.Start();
            enqueued = other.Join(TimeSpan.FromSeconds(2));
            return Never;
        }, Due);

        await Task.Run(() => Tick(), TestContext.Current.CancellationToken);

        enqueued.Should().BeTrue();
    }

    private static TimeSpan Count(ref int runs, TimeSpan next)
    {
        runs++;
        return next;
    }

    private void Tick(double ms = 10) => _events.Update(new TickContext(_clock, TimeSpan.FromMilliseconds(ms), _clock.Now));

    private sealed class ErrorLog : ILogger<EventSystem>
    {
        public List<string> Errors { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Error) Errors.Add(formatter(state, exception));
        }
    }
}
