using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using AwesomeAssertions;
using Core.Tests.Extensions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NSubstitute;
using QuantumCore;
using QuantumCore.API;
using QuantumCore.API.Core.Timekeeping;
using QuantumCore.API.Game.World;
using QuantumCore.Core.Event;
using QuantumCore.Game;
using QuantumCore.Game.Extensions;
using QuantumCore.Networking;
using Xunit;

namespace Core.Tests;

public class GameServerStartupTests
{
    [Fact]
    public async Task StartAsync_GamePortOnlyAcceptsAfterTheWorldIsLoadedAsync()
    {
        // S1-33: ServerBase.StartAsync opened the port before GameServer.ExecuteAsync had loaded the world (and
        // GameServer then started a second accept loop), so clients got in before there was a world to enter
        var ct = TestContext.Current.CancellationToken;
        var port = GetFreePort();
        var worldLoaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var world = Substitute.For<IWorld>();
        world.InitAsync().Returns(worldLoaded.Task);
        var provider = new ServiceCollection()
            .AddKeyedSingleton(HostingOptions.MODE_GAME, Substitute.For<IPacketManager>())
            .AddSingleton(Substitute.For<ICommandManager>())
            .AddSingleton(world)
            .AddSingleton(new ServerClock(TimeProvider.System))
            .AddSingleton<EventSystem>()
            .AddOptions<HostingOptions>(HostingOptions.MODE_GAME)
            .Configure(options =>
            {
                options.Port = port;
                options.IpAddress = "127.0.0.1";
            })
            .Services
            .AddQuantumCoreTestLogger()
            .BuildServiceProvider();
        using var server = ActivatorUtilities.CreateInstance<GameServer>(provider);

        await server.StartAsync(ct);
        try
        {
            using (var early = new TcpClient())
            {
                var connect = () => early.ConnectAsync(IPAddress.Loopback, port, ct).AsTask();
                await connect.Should().ThrowAsync<SocketException>("the world is still loading");
            }

            server.Listening.IsCompleted.Should().BeFalse("the world is still loading");
            worldLoaded.SetResult();

            // the port opens from ExecuteAsync on another thread right after the world is loaded; Listening is
            // the signal the LoadTest and the E2E server wait for, so the port must accept as soon as it completes
            await server.Listening.WaitAsync(TimeSpan.FromSeconds(10), ct);
            using var late = new TcpClient();
            await late.ConnectAsync(IPAddress.Loopback, port, ct);

            late.Connected.Should().BeTrue();
        }
        finally
        {
            worldLoaded.TrySetResult(); // or StopAsync waits forever for ExecuteAsync
            await server.StopAsync(ct);
        }
    }

    [Fact]
    public async Task StartAsync_TicksOnADedicatedThreadThatStopAsyncEndsAsync()
    {
        // S1-01 (ADR-001 step 1): the tick has its own thread, off the thread pool, and stops with the server
        var ct = TestContext.Current.CancellationToken;
        var ticked = new TaskCompletionSource<(Thread Thread, bool Pool, bool Background)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ticks = 0;
        var world = Substitute.For<IWorld>();
        world.InitAsync().Returns(Task.CompletedTask);
        world.When(x => x.Update(Arg.Any<TickContext>())).Do(_ =>
        {
            Interlocked.Increment(ref ticks);
            var thread = Thread.CurrentThread;
            ticked.TrySetResult((thread, thread.IsThreadPoolThread, thread.IsBackground));
        });
        var provider = new ServiceCollection()
            .AddKeyedSingleton(HostingOptions.MODE_GAME, Substitute.For<IPacketManager>())
            .AddSingleton(Substitute.For<ICommandManager>())
            .AddSingleton(world)
            .AddSingleton(new ServerClock(TimeProvider.System))
            .AddSingleton<EventSystem>()
            .AddOptions<HostingOptions>(HostingOptions.MODE_GAME)
            .Configure(options =>
            {
                options.Port = GetFreePort();
                options.IpAddress = "127.0.0.1";
            })
            .Services
            .AddQuantumCoreTestLogger()
            .BuildServiceProvider();
        using var server = ActivatorUtilities.CreateInstance<GameServer>(provider);

        await server.StartAsync(ct);
        var (thread, pool, background) = await ticked.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
        await server.StopAsync(ct);

        pool.Should().BeFalse();
        background.Should().BeTrue();
        // the thread completes ExecuteAsync as its last step, so it is gone right after
        thread.Join(TimeSpan.FromSeconds(1)).Should().BeTrue("StopAsync waits for the tick thread to end");
        var stoppedAt = Volatile.Read(ref ticks);
        await Task.Delay(50, ct);
        Volatile.Read(ref ticks).Should().Be(stoppedAt, "no tick runs after StopAsync");
    }

    [Theory]
    [InlineData(null, 10)] // the default
    [InlineData(50, 20)]
    [InlineData(25, 40)]
    public async Task Tick_LastsWhatTheTickRateSaysAsync(int? rate, int periodMs)
    {
        // S2-02: Game:TickRate. The first tick's game time is one period
        var ct = TestContext.Current.CancellationToken;
        var ticked = new TaskCompletionSource<TimeSpan>(TaskCreationOptions.RunContinuationsAsynchronously);
        var world = Substitute.For<IWorld>();
        world.InitAsync().Returns(Task.CompletedTask);
        world.When(x => x.Update(Arg.Any<TickContext>())).Do(x => ticked.TrySetResult(x.Arg<TickContext>().Delta));
        var provider = new ServiceCollection()
            .AddKeyedSingleton(HostingOptions.MODE_GAME, Substitute.For<IPacketManager>())
            .AddSingleton(Substitute.For<ICommandManager>())
            .AddSingleton(world)
            .AddSingleton(new ServerClock(TimeProvider.System))
            .AddSingleton<EventSystem>()
            .Configure<GameOptions>(options => options.TickRate = rate ?? options.TickRate)
            .Configure<HostingOptions>(HostingOptions.MODE_GAME, options =>
            {
                options.Port = GetFreePort();
                options.IpAddress = "127.0.0.1";
            })
            .AddQuantumCoreTestLogger()
            .BuildServiceProvider();
        using var server = ActivatorUtilities.CreateInstance<GameServer>(provider);

        await server.StartAsync(ct);
        var delta = await ticked.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
        await server.StopAsync(ct);

        delta.Should().Be(TimeSpan.FromMilliseconds(periodMs));
    }

    [Fact]
    public async Task Tick_WorldThrowsEveryTick_LogsAtMostOnceASecondAsync()
    {
        // "Tick failed" was logged on every failing tick: 100 a second when a system breaks for good
        var ct = TestContext.Current.CancellationToken;
        var updates = 0;
        var failing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var world = Substitute.For<IWorld>();
        world.InitAsync().Returns(Task.CompletedTask);
        world.When(x => x.Update(Arg.Any<TickContext>())).Do(_ =>
        {
            if (Interlocked.Increment(ref updates) == 20) failing.TrySetResult();
            throw new InvalidOperationException("broken system");
        });
        var logger = Substitute.For<ILogger<GameServer>>();
        var provider = new ServiceCollection()
            .AddKeyedSingleton(HostingOptions.MODE_GAME, Substitute.For<IPacketManager>())
            .AddSingleton(Substitute.For<ICommandManager>())
            .AddSingleton(world)
            .AddSingleton(new ServerClock(TimeProvider.System))
            .AddSingleton<EventSystem>()
            .AddOptions<HostingOptions>(HostingOptions.MODE_GAME)
            .Configure(options =>
            {
                options.Port = GetFreePort();
                options.IpAddress = "127.0.0.1";
            })
            .Services
            .AddQuantumCoreTestLogger()
            .AddSingleton(logger)
            .BuildServiceProvider();
        using var server = ActivatorUtilities.CreateInstance<GameServer>(provider);

        var started = Stopwatch.StartNew();
        await server.StartAsync(ct);
        await failing.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
        await server.StopAsync(ct);

        var errors = logger.ReceivedCalls().Count(x => x.GetMethodInfo().Name == nameof(ILogger.Log) &&
                                                       x.GetArguments()[0] is LogLevel.Error);
        errors.Should().BeGreaterThan(0).And.BeLessThanOrEqualTo(1 + (int)started.Elapsed.TotalSeconds,
            "20 failing ticks, at most one log a second");
    }

    private static ushort GetFreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = (ushort)((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
