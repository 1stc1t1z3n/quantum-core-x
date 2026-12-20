using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using QuantumCore;
using QuantumCore.API;
using QuantumCore.API.Core.Timekeeping;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Packets;
using QuantumCore.API.PluginTypes;
using QuantumCore.Core.Networking;
using QuantumCore.Networking;
using Xunit;

namespace Core.Tests;

/// <summary>S1-15: phase filter in ServerBase.CallListenerAsync (SEC-15, SEC-16)</summary>
public class PhaseFilterTests
{
    [Theory]
    [InlineData(EPhase.GAME, true, false)]
    [InlineData(EPhase.SELECT, false, false)] // after login: dropped, connection kept
    [InlineData(EPhase.LOADING, false, false)]
    [InlineData(EPhase.LOGIN, false, true)] // before login: closed (SEC-16)
    [InlineData(EPhase.HANDSHAKE, false, true)]
    public async Task GamePacket_RunsOnlyInGamePhaseAsync(EPhase phase, bool runs, bool closes)
    {
        var (server, connection) = Create(phase, typeof(GameOnlyProbe));

        await server.CallListenerAsync(connection, new ChatIncoming { Message = "x" });

        GameOnlyProbe.Calls.Should().Be(runs ? 1 : 0);
        connection.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(IConnection.Close))
            .Should().Be(closes ? 1 : 0);
    }

    [Theory]
    [InlineData(EPhase.LOGIN, true)]
    [InlineData(EPhase.GAME, false)]
    public async Task PacketPhaseAttribute_ListsThePhasesAsync(EPhase phase, bool runs)
    {
        var (server, connection) = Create(phase, typeof(LoginOnlyProbe));

        await server.CallListenerAsync(connection, new ChatIncoming { Message = "x" });

        LoginOnlyProbe.Calls.Should().Be(runs ? 1 : 0);
    }

    private static (TestServer, IConnection) Create(EPhase phase, Type handlerType)
    {
        GameOnlyProbe.Calls = 0;
        LoginOnlyProbe.Calls = 0;
        var services = new ServiceCollection().AddOptions().BuildServiceProvider();
        var packetManager = new PacketManager(NullLogger<PacketManager>.Instance, [typeof(ChatIncoming)],
            [handlerType]);
        var connection = Substitute.For<IGameConnection>();
        connection.Phase.Returns(phase);
        return (new TestServer(packetManager, services), connection);
    }

    private sealed class TestServer(IPacketManager packetManager, IServiceProvider services)
        : ServerBase<IConnection>(packetManager, NullLogger.Instance, services, new ServerClock(TimeProvider.System),
            HostingOptions.MODE_GAME)
    {
        protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.CompletedTask;
    }
}

// ponytail: static counters, so the theories of one class must not run in parallel (xunit runs a class serially)
public class GameOnlyProbe : IGamePacketHandler<ChatIncoming>
{
    public static int Calls { get; set; }

    public Task ExecuteAsync(GamePacketContext<ChatIncoming> ctx, CancellationToken token = default)
    {
        Calls++;
        return Task.CompletedTask;
    }
}

[PacketPhase(EPhase.LOGIN)]
public class LoginOnlyProbe : IGamePacketHandler<ChatIncoming>
{
    public static int Calls { get; set; }

    public Task ExecuteAsync(GamePacketContext<ChatIncoming> ctx, CancellationToken token = default)
    {
        Calls++;
        return Task.CompletedTask;
    }
}
