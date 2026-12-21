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
using QuantumCore.Networking;
using Xunit;

namespace Core.Tests;

/// <summary>
/// S2-03: ServerBase.CallListenerAsync hands the packet to its handler without reflection per packet. What it did
/// with reflection stays: a scope and a new handler per packet, the scope released when the handler fails, the
/// failure logged with the handler's own exception, and the await back on the caller's context.
/// </summary>
public class PacketDispatchTests
{
    [Fact]
    public async Task HandlerThatThrows_IsLoggedWithItsOwnExceptionTypeAsync()
    {
        // Invoke used to wrap a throw before the first await in a TargetInvocationException
        var (server, connection, state) = Create(typeof(ThrowsAtOnce));

        await server.CallListenerAsync(connection, new ChatIncoming { Message = "x" });

        var logged = state.Errors.Should().ContainSingle().Subject;
        logged.Exception.Should().BeOfType<InvalidOperationException>().Which.Message.Should().Be("sync bug");
        logged.Message.Should().Contain(nameof(ThrowsAtOnce));
    }

    [Fact]
    public async Task HandlerThatThrowsAfterAnAwait_IsLoggedWithItsOwnExceptionTypeAsync()
    {
        var (server, connection, state) = Create(typeof(ThrowsLater));

        await server.CallListenerAsync(connection, new ChatIncoming { Message = "x" });

        state.Errors.Should().ContainSingle().Which.Exception.Should().BeOfType<ArgumentException>();
        Closes(connection).Should().Be(0);
    }

    [Theory]
    [InlineData(typeof(ScopedOk), 0)]
    [InlineData(typeof(ScopedThrowsAtOnce), 1)]
    [InlineData(typeof(ScopedThrowsLater), 1)]
    public async Task Scope_IsReleasedOnceWhetherTheHandlerWorksOrFailsAsync(Type handler, int errors)
    {
        var (server, connection, state) = Create(handler);

        await server.CallListenerAsync(connection, new ChatIncoming { Message = "x" });

        state.ScopedCreated.Should().Be(1);
        state.ScopedDisposed.Should().Be(1);
        state.Errors.Should().HaveCount(errors);
    }

    [Fact]
    public async Task EachPacket_GetsANewHandlerAndANewScopeAsync()
    {
        var (server, connection, state) = Create(typeof(Counting));

        await server.CallListenerAsync(connection, new ChatIncoming { Message = "x" });
        await server.CallListenerAsync(connection, new ChatIncoming { Message = "y" });
        await server.CallListenerAsync(connection, new ChatIncoming { Message = "z" });

        // a handler that kept state would count 1, 2, 3
        state.Seen.Should().Equal("x:1", "y:1", "z:1");
        state.ScopedCreated.Should().Be(3);
        state.ScopedDisposed.Should().Be(3);
    }

    [Fact]
    public async Task HandlerOfAPlugin_ReplacingTheDefaultOne_RunsWithItsScopedServicesAsync()
    {
        // A plugin registers its handler from outside, in the packet manager's list, last: it wins
        var (server, connection, state) = Create(typeof(Counting), typeof(PluginHandler));

        await server.CallListenerAsync(connection, new ChatIncoming { Message = "x" });

        state.Seen.Should().Equal("plugin:x");
        state.ScopedCreated.Should().Be(1);
        state.ScopedDisposed.Should().Be(1);
    }

    [Fact]
    public async Task AuthServer_HandsThePacketToTheAuthHandlerAsync()
    {
        var state = new State();
        var services = Services(state);
        var packetManager = new PacketManager(NullLogger<PacketManager>.Instance, [typeof(ChatIncoming)],
            [typeof(AuthHandler)]);
        var connection = Substitute.For<IAuthConnection>();
        connection.Phase.Returns(EPhase.LOGIN);
        using var server = new TestServer(packetManager, services, state, HostingOptions.MODE_AUTH);

        await server.CallListenerAsync(connection, new ChatIncoming { Message = "x" });

        state.Seen.Should().Equal("auth:x");
    }

    [Fact]
    public async Task HandlerOfTheOtherMode_IsLoggedAsAHandlerErrorAndTheConnectionKeptAsync()
    {
        var (server, connection, state) = Create(typeof(AuthHandler));

        await server.CallListenerAsync(connection, new ChatIncoming { Message = "x" });

        state.Errors.Should().ContainSingle();
        state.Seen.Should().BeEmpty();
        Closes(connection).Should().Be(0);
    }

    [Theory]
    [InlineData(typeof(NotCreatable))]
    [InlineData(typeof(OpenGeneric<>))] // an ArgumentException, not an InvalidOperationException
    public async Task HandlerThatCannotBeCreated_IsLoggedAsAHandlerErrorAndTheConnectionKeptAsync(Type handler)
    {
        var (server, connection, state) = Create(handler);

        await server.CallListenerAsync(connection, new ChatIncoming { Message = "x" });

        state.Errors.Should().ContainSingle();
        Closes(connection).Should().Be(0);
    }

    [Fact]
    public async Task HandlerWithSeveralConstructors_UsesTheOneTheServicesSatisfyAsync()
    {
        var (server, connection, state) = Create(typeof(TwoConstructors));

        await server.CallListenerAsync(connection, new ChatIncoming { Message = "x" });

        state.Errors.Should().BeEmpty();
        state.Seen.Should().Equal("two:x");
    }

    [Fact]
    public async Task AwaitInTheHandler_ResumesOnTheCallersContextAsync()
    {
        // The tick runs a handler under its SynchronizationContext; what comes after an await must stay there
        var (server, connection, state) = Create(typeof(Yields));
        var context = new CountingContext();
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            await server.CallListenerAsync(connection, new ChatIncoming { Message = "x" });

            SynchronizationContext.Current.Should().BeSameAs(context);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        context.Posts.Should().BeGreaterThan(0);
        state.Seen.Should().Equal("resumed:x");
    }

    private static int Closes(IConnection connection) =>
        connection.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(IConnection.Close));

    private static ServiceProvider Services(State state) => new ServiceCollection()
        .AddOptions()
        .AddSingleton(state)
        .AddScoped<ScopedService>()
        .BuildServiceProvider();

    private static (TestServer, IConnection, State) Create(params Type[] handlerTypes)
    {
        var state = new State();
        var packetManager = new PacketManager(NullLogger<PacketManager>.Instance, [typeof(ChatIncoming)],
            handlerTypes);
        var connection = Substitute.For<IGameConnection>();
        connection.Phase.Returns(EPhase.GAME);
        return (new TestServer(packetManager, Services(state), state, HostingOptions.MODE_GAME), connection, state);
    }

    public sealed class State
    {
        public ConcurrentQueue<(string Message, Exception? Exception)> ErrorQueue { get; } = new();
        public IReadOnlyCollection<(string Message, Exception? Exception)> Errors => ErrorQueue;
        public ConcurrentQueue<string> Seen { get; } = new();
        private int _created;
        private int _disposed;
        public int ScopedCreated => _created;
        public int ScopedDisposed => _disposed;
        public void Created() => Interlocked.Increment(ref _created);
        public void Disposed() => Interlocked.Increment(ref _disposed);
    }

    public sealed class ScopedService : IDisposable
    {
        private readonly State _state;

        public ScopedService(State state)
        {
            ArgumentNullException.ThrowIfNull(state);
            _state = state;
            state.Created();
        }

        public void Dispose() => _state.Disposed();
    }

    private sealed class TestServer(IPacketManager packetManager, IServiceProvider services, State state, string mode)
        : ServerBase<IConnection>(packetManager, new StateLogger(state), services,
            new ServerClock(TimeProvider.System), mode)
    {
        protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.CompletedTask;
    }

    private sealed class StateLogger(State state) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState s) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState s, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Error) state.ErrorQueue.Enqueue((formatter(s, exception), exception));
        }
    }

    private sealed class CountingContext : SynchronizationContext
    {
        public int Posts;

        public override void Post(SendOrPostCallback d, object? state)
        {
            Interlocked.Increment(ref Posts);
            ThreadPool.QueueUserWorkItem(_ =>
            {
                SetSynchronizationContext(this);
                d(state);
            });
        }
    }
}

public class ThrowsAtOnce : IGamePacketHandler<ChatIncoming>
{
    public Task ExecuteAsync(GamePacketContext<ChatIncoming> ctx, CancellationToken token = default) =>
        throw new InvalidOperationException("sync bug");
}

public class ThrowsLater : IGamePacketHandler<ChatIncoming>
{
    public async Task ExecuteAsync(GamePacketContext<ChatIncoming> ctx, CancellationToken token = default)
    {
        await Task.Yield();
        throw new ArgumentException("async bug");
    }
}

public class ScopedOk(PacketDispatchTests.ScopedService scoped) : IGamePacketHandler<ChatIncoming>
{
    public Task ExecuteAsync(GamePacketContext<ChatIncoming> ctx, CancellationToken token = default) =>
        scoped is null ? throw new InvalidOperationException() : Task.CompletedTask;
}

public class ScopedThrowsAtOnce(PacketDispatchTests.ScopedService scoped) : IGamePacketHandler<ChatIncoming>
{
    public Task ExecuteAsync(GamePacketContext<ChatIncoming> ctx, CancellationToken token = default) =>
        throw new InvalidOperationException(scoped.ToString());
}

public class ScopedThrowsLater(PacketDispatchTests.ScopedService scoped) : IGamePacketHandler<ChatIncoming>
{
    public async Task ExecuteAsync(GamePacketContext<ChatIncoming> ctx, CancellationToken token = default)
    {
        await Task.Yield();
        throw new InvalidOperationException(scoped.ToString());
    }
}

/// <summary>Keeps a counter in a field: shared between packets it would count up</summary>
public class Counting(PacketDispatchTests.State state, PacketDispatchTests.ScopedService scoped)
    : IGamePacketHandler<ChatIncoming>
{
    private int _calls;

    public Task ExecuteAsync(GamePacketContext<ChatIncoming> ctx, CancellationToken token = default)
    {
        _calls++;
        state.Seen.Enqueue($"{ctx.Packet.Message}:{_calls}");
        return scoped is null ? throw new InvalidOperationException() : Task.CompletedTask;
    }
}

public class PluginHandler(PacketDispatchTests.State state, PacketDispatchTests.ScopedService scoped)
    : IGamePacketHandler<ChatIncoming>
{
    public Task ExecuteAsync(GamePacketContext<ChatIncoming> ctx, CancellationToken token = default)
    {
        state.Seen.Enqueue($"plugin:{ctx.Packet.Message}");
        return scoped is null ? throw new InvalidOperationException() : Task.CompletedTask;
    }
}

[PacketPhase(EPhase.LOGIN, EPhase.GAME)]
public class AuthHandler(PacketDispatchTests.State state) : IAuthPacketHandler<ChatIncoming>
{
    public Task ExecuteAsync(AuthPacketContext<ChatIncoming> ctx, CancellationToken token = default)
    {
        state.Seen.Enqueue($"auth:{ctx.Packet.Message}");
        return Task.CompletedTask;
    }
}

/// <summary>No constructor the DI can use</summary>
public class NotCreatable : IGamePacketHandler<ChatIncoming>
{
    private NotCreatable()
    {
    }

    public static NotCreatable Create() => new();

    public Task ExecuteAsync(GamePacketContext<ChatIncoming> ctx, CancellationToken token = default) => Task.CompletedTask;
}

/// <summary>Nothing says what <typeparamref name="T"/> is</summary>
public class OpenGeneric<T> : IGamePacketHandler<ChatIncoming>
{
    public Task ExecuteAsync(GamePacketContext<ChatIncoming> ctx, CancellationToken token = default) =>
        Task.FromResult(default(T));
}

/// <summary>As a plugin may have: nothing registers the <see cref="Uri"/> of the second one</summary>
public class TwoConstructors(PacketDispatchTests.State state) : IGamePacketHandler<ChatIncoming>
{
    public TwoConstructors(PacketDispatchTests.State state, Uri uri) : this(state) => ArgumentNullException.ThrowIfNull(uri);

    public Task ExecuteAsync(GamePacketContext<ChatIncoming> ctx, CancellationToken token = default)
    {
        state.Seen.Enqueue($"two:{ctx.Packet.Message}");
        return Task.CompletedTask;
    }
}

public class Yields(PacketDispatchTests.State state) : IGamePacketHandler<ChatIncoming>
{
    public async Task ExecuteAsync(GamePacketContext<ChatIncoming> ctx, CancellationToken token = default)
    {
        await Task.Yield();
        state.Seen.Enqueue($"resumed:{ctx.Packet.Message}");
    }
}
