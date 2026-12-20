using AwesomeAssertions;
using Microsoft.Extensions.Time.Testing;
using QuantumCore.API.Core.Timekeeping;
using Xunit;

namespace Core.Tests;

public class ServerClockTests
{
    [Theory]
    [InlineData(10)]
    [InlineData(1500)]
    public void AdvanceAndRewind_KeepSubSecondDeltas(int ms)
    {
        // ToRawTimestampDelta divided by TicksPerSecond before multiplying: 10 ms became 0 and 1.5 s became 1 s
        var delta = TimeSpan.FromMilliseconds(ms);
        foreach (var clock in new[] { new ServerClock(new FakeTimeProvider()), new ServerClock(new NanosecondTime()) })
        {
            var now = clock.Now;

            clock.ElapsedBetween(now, clock.Advance(now, delta)).Should().Be(delta);
            clock.ElapsedBetween(clock.Rewind(now, delta), now).Should().Be(delta);
            clock.ElapsedAt(clock.AtElapsed(delta)).Should().Be(delta);
        }
    }

    [Fact]
    public void Advance_LargeDeltaAtNanosecondFrequency_DoesNotOverflow()
    {
        // 100 days × 10^9 Hz overflows a long if the ticks are multiplied by the frequency in 64 bits
        var clock = new ServerClock(new NanosecondTime());
        var now = clock.Now;
        var delta = TimeSpan.FromDays(100);

        clock.ElapsedBetween(now, clock.Advance(now, delta)).Should().Be(delta);
    }

    /// <summary>Linux-like timestamps (Stopwatch.Frequency there is 10^9)</summary>
    private sealed class NanosecondTime : TimeProvider
    {
        public override long TimestampFrequency => 1_000_000_000;
        public override long GetTimestamp() => 1_000_000_000_000;
    }
}
