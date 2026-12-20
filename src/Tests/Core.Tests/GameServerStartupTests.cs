using System.Net;
using System.Net.Sockets;
using AwesomeAssertions;
using Core.Tests.Extensions;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using QuantumCore;
using QuantumCore.API;
using QuantumCore.API.Core.Timekeeping;
using QuantumCore.API.Game.World;
using QuantumCore.Core.Event;
using QuantumCore.Game;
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

            worldLoaded.SetResult();

            // the port opens from ExecuteAsync on another thread right after the world is loaded
            using var late = new TcpClient();
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (true)
            {
                try
                {
                    await late.ConnectAsync(IPAddress.Loopback, port, ct);
                    break;
                }
                catch (SocketException) when (DateTime.UtcNow < deadline)
                {
                    await Task.Delay(50, ct);
                }
            }

            late.Connected.Should().BeTrue();
        }
        finally
        {
            worldLoaded.TrySetResult(); // or StopAsync waits forever for ExecuteAsync
            await server.StopAsync(ct);
        }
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
