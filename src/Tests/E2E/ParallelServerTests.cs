using System.Net;
using System.Net.Sockets;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using QuantumCore.API.Game.World;
using QuantumCore.Core.Event;
using Xunit;

namespace E2E;

/// <summary>Two servers in the same process at the same time do not share ports, database or world</summary>
public sealed class ParallelServerTests
{
    [Fact]
    public async Task TwoServers_SameAccountAndCharacterAtTheSameTime_StayIsolatedAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var first = new TestServer();
        await using var second = new TestServer();
        await Task.WhenAll(first.InitializeAsync().AsTask(), second.InitializeAsync().AsTask());

        // same account and character name on both: would clash if anything were shared
        var logins = await Task.WhenAll(
            first.EnterGameAsync("gemeo", "Gemeo", ct),
            second.EnterGameAsync("gemeo", "Gemeo", ct));
        await using var firstBot = logins[0].Bot;
        await using var secondBot = logins[1].Bot;

        first.Game.Port.Should().NotBe(second.Game.Port);
        foreach (var server in new[] { first, second })
        {
            var players = server.Services.GetRequiredService<IWorld>().GetPlayers();
            players.Should().ContainSingle().Which.Name.Should().Be("Gemeo");
        }

        // both databases handed out the first free PID after the seeded Admin
        logins[0].Character.Id.Should().Be(2);
        logins[1].Character.Id.Should().Be(2);
    }

    [Fact]
    public async Task InitializeAsync_GamePortTakenBeforeTheServerBindsIt_StartsOnOtherPortsAsync()
    {
        // CI (055c335d): the free game port was taken between GetFreePorts and the bind. Stopping the failed host
        // rethrew the bind error, so the retry threw instead of trying other ports, and DisposeAsync then stopped
        // the disposed host again (ObjectDisposedException from ServerBase.StopAsync)
        using var taken = new TcpListener(IPAddress.Loopback, 0);
        taken.Start();
        var takenPort = (ushort)((IPEndPoint)taken.LocalEndpoint).Port;
        var attempts = 0;
        await using var server = new TestServer
        {
            FreePorts = () => ++attempts == 1 ? (TestServer.GetFreePorts().Auth, takenPort) : TestServer.GetFreePorts()
        };

        await server.InitializeAsync();

        attempts.Should().Be(2);
        server.Game.Port.Should().NotBe(takenPort);
    }

    [Fact]
    public async Task InitializeAsync_AuthPortTakenBeforeTheServerBindsIt_StartsOnOtherPortsAsync()
    {
        // CI of #176 (Linux): the auth binds in ExecuteAsync, there after StartAsync returned, so its failed bind went
        // unseen; the tests then logged into the server that held the port (another test class's) and got WRONGPWD.
        // AuthBindDelay gives that order on every OS (on Windows the bind used to fail inside StartAsync)
        using var taken = new TcpListener(IPAddress.Loopback, 0);
        taken.Start();
        var takenPort = (ushort)((IPEndPoint)taken.LocalEndpoint).Port;
        var attempts = 0;
        await using var server = new TestServer
        {
            FreePorts = () => ++attempts == 1 ? (takenPort, TestServer.GetFreePorts().Game) : TestServer.GetFreePorts(),
            AuthBindDelay = TimeSpan.FromMilliseconds(100),
        };

        await server.InitializeAsync();

        attempts.Should().Be(2);
        server.Auth.Port.Should().NotBe(takenPort);
    }

    [Fact]
    public async Task TwoServers_OneSecondEvent_RunsOncePerServerAfterOneSecondAsync()
    {
        // S1-24: the event system was static, so every server's tick advanced the same events and with two
        // servers a 1 s event ran after ~0.5 s (750 ms leaves room for a slow CI)
        var ct = TestContext.Current.CancellationToken;
        await using var first = new TestServer();
        await using var second = new TestServer();
        await Task.WhenAll(first.InitializeAsync().AsTask(), second.InitializeAsync().AsTask());

        var servers = new[] { first, second };
        var fired = new TaskCompletionSource<TimeSpan>[servers.Length];
        var runs = new int[servers.Length];
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < servers.Length; i++)
        {
            var n = i;
            fired[n] = new TaskCompletionSource<TimeSpan>(TaskCreationOptions.RunContinuationsAsynchronously);
            servers[n].Services.GetRequiredService<EventSystem>().EnqueueEvent(() =>
            {
                Interlocked.Increment(ref runs[n]);
                fired[n].TrySetResult(clock.Elapsed);
                return TimeSpan.Zero;
            }, TimeSpan.FromSeconds(1));
        }

        var elapsed = await Task.WhenAll(fired.Select(x => x.Task)).WaitAsync(TimeSpan.FromSeconds(10), ct);
        await Task.Delay(TimeSpan.FromSeconds(1), ct); // a second run would show up here

        first.Services.GetRequiredService<EventSystem>().Should()
            .NotBeSameAs(second.Services.GetRequiredService<EventSystem>());
        runs.Should().Equal(1, 1);
        elapsed.Should().AllSatisfy(t => t.Should().BeGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(750)));
    }
}
