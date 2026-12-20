using System.Net;
using AwesomeAssertions;
using QuantumCore.Core.Networking;
using Xunit;

namespace Core.Tests;

/// <summary>S1-84: connections open at once per IP address (IPv6 per /64)</summary>
public class ConnectionLimiterTests
{
    private static readonly IPAddress Ip = IPAddress.Parse("203.0.113.7");

    [Fact]
    public void SixthFromOneIp_IsRefused_AndAnotherIpIsNot()
    {
        var limiter = new ConnectionLimiter(5);

        for (var i = 0; i < 5; i++) limiter.TryAcquire(Ip).Should().BeTrue($"connection {i + 1} of 5");

        limiter.TryAcquire(Ip).Should().BeFalse();
        limiter.TryAcquire(IPAddress.Parse("203.0.113.8")).Should().BeTrue();
    }

    [Fact]
    public void AfterARelease_OneMoreGetsIn_AndAllReleasedLeavesNothing()
    {
        var limiter = new ConnectionLimiter(5);
        for (var i = 0; i < 5; i++) limiter.TryAcquire(Ip);

        limiter.Release(Ip);

        limiter.TryAcquire(Ip).Should().BeTrue();
        limiter.TryAcquire(Ip).Should().BeFalse();
        for (var i = 0; i < 5; i++) limiter.Release(Ip);
        limiter.Count.Should().Be(0);
    }

    [Fact]
    public void Ipv6_CountsPerSlash64_AndMappedIpv4IsTheIpv4()
    {
        var limiter = new ConnectionLimiter(2);

        limiter.TryAcquire(IPAddress.Parse("2001:db8:1:2::1")).Should().BeTrue();
        limiter.TryAcquire(IPAddress.Parse("2001:db8:1:2:ffff:ffff:ffff:ffff")).Should().BeTrue();
        limiter.TryAcquire(IPAddress.Parse("2001:db8:1:2:abcd::9")).Should().BeFalse("the same /64");
        limiter.TryAcquire(IPAddress.Parse("2001:db8:1:3::1")).Should().BeTrue("another /64");

        limiter.TryAcquire(Ip).Should().BeTrue();
        limiter.TryAcquire(Ip.MapToIPv6()).Should().BeTrue();
        limiter.TryAcquire(Ip.MapToIPv6()).Should().BeFalse("::ffff:203.0.113.7 is 203.0.113.7");
    }

    // A Release that saw 1 and removed the entry whatever it held then would drop a slot taken meanwhile: more
    // than the limit open. Two connections at a time race on one IP; the remove must compare the count.
    [Fact]
    public async Task ReleaseRacingAnAcquire_NeverDropsASlotTakenMeanwhileAsync()
    {
        var limiter = new ConnectionLimiter(2);
        var open = 0;
        var over = 0;

        // a slot dropped stays dropped: once one is, the threads waiting fill it, and three are open together
        await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Task.Run(() =>
        {
            for (var i = 0; i < 100_000 && Volatile.Read(ref over) == 0; i++)
            {
                if (!limiter.TryAcquire(Ip)) continue;
                if (Interlocked.Increment(ref open) > 2) Interlocked.Increment(ref over);
                Thread.SpinWait(20);
                Interlocked.Decrement(ref open);
                limiter.Release(Ip);
            }
        }, TestContext.Current.CancellationToken)));

        over.Should().Be(0);
        limiter.Count.Should().Be(0);
    }

    [Fact]
    public void Zero_IsNoLimit()
    {
        var limiter = new ConnectionLimiter(0);

        for (var i = 0; i < 1000; i++) limiter.TryAcquire(Ip).Should().BeTrue();
        limiter.Count.Should().Be(0, "nothing is counted");
    }

    [Fact]
    public async Task ThousandAcceptsAndClosesInParallel_NeverOverTheLimit_EndAtZeroAsync()
    {
        var limiter = new ConnectionLimiter(5);
        var ips = Enumerable.Range(0, 4).Select(i => IPAddress.Parse($"198.51.100.{i}")).ToArray();
        var open = new int[ips.Length];
        var over = 0;

        await Parallel.ForEachAsync(Enumerable.Range(0, 1000),
            new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = TestContext.Current.CancellationToken },
            async (i, _) =>
            {
                var at = i % ips.Length;
                if (!limiter.TryAcquire(ips[at])) return;
                if (Interlocked.Increment(ref open[at]) > 5) Interlocked.Increment(ref over);
                await Task.Yield();
                Interlocked.Decrement(ref open[at]);
                limiter.Release(ips[at]);
            });

        over.Should().Be(0);
        limiter.Count.Should().Be(0);
        for (var i = 0; i < 5; i++) limiter.TryAcquire(ips[0]).Should().BeTrue("nothing leaked");
    }
}
