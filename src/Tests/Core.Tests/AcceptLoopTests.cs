using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using AwesomeAssertions;
using QuantumCore.Core.Networking;
using Xunit;

namespace Core.Tests;

/// <summary>A failing accept (EMFILE, any error) is retried with a delay; it stopped the accepts for good before</summary>
public class AcceptLoopTests
{
    [Fact]
    public async Task AfterTwentyFailures_StillAccepts_OneAcceptAtATime_LoggedOnceASecond_NoSpinAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var endPoint = (IPEndPoint)listener.LocalEndpoint;
        const int Failures = 20;
        var calls = 0;
        var pending = 0;
        var maxPending = 0;
        var accepted = new List<TcpClient>();
        var gotThree = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var logger = new ListLogger();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);

        async ValueTask<TcpClient> AcceptAsync(CancellationToken token)
        {
            var now = Interlocked.Increment(ref pending);
            InterlockedMax(ref maxPending, now);
            try
            {
                if (Interlocked.Increment(ref calls) <= Failures)
                {
                    await Task.Yield();
                    throw new SocketException((int)SocketError.TooManyOpenSockets); // EMFILE
                }

                return await listener.AcceptTcpClientAsync(token);
            }
            finally
            {
                Interlocked.Decrement(ref pending);
            }
        }

        var loop = new AcceptLoop(AcceptAsync, client =>
        {
            lock (accepted)
            {
                accepted.Add(client);
                if (accepted.Count == 3) gotThree.TrySetResult();
            }
        }, logger) { MinDelay = TimeSpan.FromMilliseconds(10), MaxDelay = TimeSpan.FromMilliseconds(50) };
        var time = Stopwatch.StartNew();
        var running = loop.RunAsync(stop.Token);

        var clients = new List<TcpClient>();
        for (var i = 0; i < 3; i++)
        {
            var client = new TcpClient();
            await client.ConnectAsync(endPoint, ct); // in the backlog until the failures are over
            clients.Add(client);
        }

        await gotThree.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);
        var elapsed = time.Elapsed;
        await stop.CancelAsync();
        await running.WaitAsync(TimeSpan.FromSeconds(10), ct);

        maxPending.Should().Be(1, "never two accepts pending");
        // 10 + 20 + 40 + 17 x 50 ms of delays: no tight loop
        elapsed.Should().BeGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(900));
        var warnings = logger.Messages.Count(m => m.StartsWith("Accepting a connection failed", StringComparison.Ordinal));
        warnings.Should().BeGreaterThanOrEqualTo(1).And.BeLessThanOrEqualTo((int)elapsed.TotalSeconds + 1,
            "at most once a second, not once per failure");
        var callsWhenStopped = Volatile.Read(ref calls);
        await Task.Delay(100, ct);
        calls.Should().Be(callsWhenStopped, "stopped: no accept after it");
        foreach (var client in clients.Concat(accepted)) client.Dispose();
    }

    [Fact]
    public async Task Stopped_WhileWaitingToRetry_EndsAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var calls = 0;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var loop = new AcceptLoop(_ =>
        {
            Interlocked.Increment(ref calls);
            throw new SocketException((int)SocketError.TooManyOpenSockets);
        }, _ => { }, new ListLogger()) { MinDelay = TimeSpan.FromSeconds(30) };

        var running = loop.RunAsync(stop.Token);
        await stop.CancelAsync();

        await running.WaitAsync(TimeSpan.FromSeconds(10), ct);
        calls.Should().Be(1);
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int current;
        while (value > (current = Volatile.Read(ref target)) &&
               Interlocked.CompareExchange(ref target, value, current) != current)
        {
        }
    }
}
