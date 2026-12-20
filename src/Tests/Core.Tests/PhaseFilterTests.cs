using System.Collections.Concurrent;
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
using QuantumCore.Game.PacketHandlers.Game;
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

    [Fact]
    public async Task PluginReplacingHandlerWithoutAttribute_KeepsThePhasesOfTheReplacedOneAsync()
    {
        // Registration order: the plugin comes last and wins (PacketManager), like replacing TokenLoginHandler
        var (server, connection) = Create(EPhase.LOGIN, typeof(LoginOnlyProbe), typeof(PluginProbe));

        await server.CallListenerAsync(connection, new ChatIncoming { Message = "x" });

        PluginProbe.Calls.Should().Be(1);
        LoginOnlyProbe.Calls.Should().Be(0);
        Closes(connection).Should().Be(0);
    }

    [Fact]
    public async Task CharacterMoveInLogin_IsIgnoredWithoutClosingAsync()
    {
        // The original ignores moves in the login phase (they can still come right after a warp)
        var (server, connection) = CreateFor(EPhase.LOGIN, [typeof(CharacterMove)], [typeof(CharacterMoveHandler)]);

        await server.CallListenerAsync(connection, new CharacterMove());

        Closes(connection).Should().Be(0);
    }

    [Fact]
    public async Task PacketWithoutHandler_IsLoggedAtMostOnceASecondWithoutPayloadAsync()
    {
        var (server, connection) = CreateFor(EPhase.LOGIN, [typeof(ChatIncoming)], []);

        for (var i = 0; i < 10; i++)
        {
            await server.CallListenerAsync(connection, new ChatIncoming { Message = "segredo" });
        }

        server.Log.Messages.Should().ContainSingle(m => m.Contains("Could not find a handler"));
        server.Log.Messages.Should().NotContain(m => m.Contains("segredo"));
    }

    [Fact]
    public async Task PacketWithoutHandler_IsDroppedAndTheNextOneRunsAsync()
    {
        // S1-06: a known packet without handler was read whole, so it is dropped and the stream stays in sync
        var (server, connection) =
            CreateFor(EPhase.GAME, [typeof(ChatIncoming), typeof(CharacterMove)], [typeof(GameOnlyProbe)]);

        await server.CallListenerAsync(connection, new CharacterMove());
        await server.CallListenerAsync(connection, new ChatIncoming { Message = "x" });

        GameOnlyProbe.Calls.Should().Be(1);
        Closes(connection).Should().Be(0);
    }

    [Fact]
    public async Task HandlerException_IsLoggedOnceASecondAndKeepsTheConnectionAsync()
    {
        // S1-06 / SEC-07: the request is dropped, the connection and the next packets go on
        var (server, connection) = Create(EPhase.GAME, typeof(ThrowingProbe));

        for (var i = 0; i < 3; i++)
        {
            await server.CallListenerAsync(connection, new ChatIncoming { Message = "x" });
        }

        ThrowingProbe.Calls.Should().Be(3);
        Closes(connection).Should().Be(0);
        server.Log.Messages.Should().ContainSingle(m => m.Contains(nameof(ThrowingProbe)));
    }

    private static int Closes(IConnection connection) =>
        connection.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(IConnection.Close));

    private static (TestServer, IConnection) Create(EPhase phase, params Type[] handlerTypes) =>
        CreateFor(phase, [typeof(ChatIncoming)], handlerTypes);

    private static (TestServer, IConnection) CreateFor(EPhase phase, Type[] packetTypes, Type[] handlerTypes)
    {
        GameOnlyProbe.Calls = 0;
        LoginOnlyProbe.Calls = 0;
        PluginProbe.Calls = 0;
        ThrowingProbe.Calls = 0;
        var services = new ServiceCollection().AddOptions().BuildServiceProvider();
        var packetManager = new PacketManager(NullLogger<PacketManager>.Instance, packetTypes, handlerTypes);
        var connection = Substitute.For<IGameConnection>();
        connection.Phase.Returns(phase);
        return (new TestServer(packetManager, services, new ListLogger()), connection);
    }

    private sealed class TestServer(IPacketManager packetManager, IServiceProvider services, ListLogger log)
        : ServerBase<IConnection>(packetManager, log, services, new ServerClock(TimeProvider.System),
            HostingOptions.MODE_GAME)
    {
        public ListLogger Log { get; } = log;

        protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.CompletedTask;
    }
}

internal sealed class ListLogger : ILogger
{
    public ConcurrentQueue<string> Messages { get; } = new();
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
        Func<TState, Exception?, string> formatter) => Messages.Enqueue(formatter(state, exception));
}

// A plugin's replacement for LoginOnlyProbe, without [PacketPhase]
public class PluginProbe : IGamePacketHandler<ChatIncoming>
{
    public static int Calls { get; set; }

    public Task ExecuteAsync(GamePacketContext<ChatIncoming> ctx, CancellationToken token = default)
    {
        Calls++;
        return Task.CompletedTask;
    }
}

public class ThrowingProbe : IGamePacketHandler<ChatIncoming>
{
    public static int Calls { get; set; }

    public Task ExecuteAsync(GamePacketContext<ChatIncoming> ctx, CancellationToken token = default)
    {
        Calls++;
        throw new InvalidOperationException("handler bug");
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
