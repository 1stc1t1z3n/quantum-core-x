using System.Net;
using System.Net.Sockets;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using QuantumCore.API;
using QuantumCore.API.Game.World;
using QuantumCore.API.Packets;
using QuantumCore.Caching;
using QuantumCore.Core.Event;
using QuantumCore.Game;
using QuantumCore.Networking;

namespace Game.Tests;

/// <summary>S2-01: what a game connection sends on the tick leaves when the tick ends, the rest at once</summary>
public class TickSendTests
{
    [Fact]
    public async Task OnTheTick_OneWriteWhenItEnds_OffTheTick_AtOnceAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var client = new TcpClient();
        await client.ConnectAsync((IPEndPoint)listener.LocalEndpoint, ct);
        using var services = new ServiceCollection().AddSingleton<SimulationThread>().BuildServiceProvider();
        var simulation = services.GetRequiredService<SimulationThread>();
        using var connection = new TokenSessionTests.TestGameConnection(Substitute.For<IServerBase>(),
            await listener.AcceptTcpClientAsync(ct), NullLogger<GameConnection>.Instance, Substitute.For<IWorld>(),
            Substitute.For<IPacketReader>(), Substitute.For<ICacheManager>(), new EventSystem(), services);
        var size = new CharacterMoveOut().GetSize();
        var buffer = new byte[size * 10];

        for (var tick = 1; tick <= 2; tick++)
        {
            var writes = connection.SocketWrites;
            var during = -1L;
            var thread = new Thread(() =>
            {
                simulation.Enter();
                for (var i = 0; i < 10; i++) connection.Send(new CharacterMoveOut { Vid = (uint)i });
                Thread.Sleep(50); // a writer started too early would have written by now
                during = connection.SocketWrites;
                simulation.Unsent.Should().ContainSingle("once per tick");
                simulation.SendUnsent();
                simulation.Exit();
            });
            thread.Start();
            thread.Join(TimeSpan.FromSeconds(10)).Should().BeTrue();

            await ReadAsync(client, buffer, ct);
            during.Should().Be(writes, "nothing leaves before the tick ends");
            connection.SocketWrites.Should().Be(writes + 1);
            simulation.Unsent.Should().BeEmpty();
        }

        connection.Send(new CharacterMoveOut()); // the login, a handler off the tick
        await ReadAsync(client, buffer.AsMemory(0, size), ct);
    }

    private static async Task ReadAsync(TcpClient client, Memory<byte> buffer, CancellationToken ct) =>
        await client.GetStream().ReadExactlyAsync(buffer, ct).AsTask().WaitAsync(TimeSpan.FromSeconds(10), ct);
}
