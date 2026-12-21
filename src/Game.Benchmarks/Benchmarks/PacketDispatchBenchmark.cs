using BenchmarkDotNet.Attributes;
using Microsoft.Extensions.DependencyInjection;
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
using QuantumCore.Tests;

namespace Game.Benchmarks.Benchmarks;

/// <summary>
/// S2-03: what ServerBase.CallListenerAsync costs per packet that is not movement or combat: finding the handler,
/// the scope, the handler, the call. An empty handler, and one that takes a scoped service.
/// </summary>
[MemoryDiagnoser]
#pragma warning disable CA1063 // implement IDisposable correctly - not requried here
public class PacketDispatchBenchmark : IDisposable
{
    private BenchServer _server = null!;
    private ServiceProvider _services = null!;
    private FakeConnection _connection = null!;
    private readonly ChatIncoming _packet = new() { Message = "x" };

    [Params(false, true)] public bool Scoped;

    [GlobalSetup]
    public void GlobalSetup()
    {
        var services = _services = new ServiceCollection().AddOptions().AddScoped<ScopedDependency>()
            .BuildServiceProvider();
        var packetManager = new PacketManager(NullLogger<PacketManager>.Instance, [typeof(ChatIncoming)],
            [Scoped ? typeof(ScopedHandler) : typeof(EmptyHandler)]);
        _server = new BenchServer(packetManager, services);
        _connection = new FakeConnection(Substitute.For<IServerBase>()) { Phase = EPhase.GAME };
    }

    // both complete synchronously: the benchmark only awaits an already completed task
    [Benchmark]
    public Task DispatchAsync() => _server.CallListenerAsync(_connection, _packet);

    /// <summary>The floor: a scope per packet and nothing else, which the one-scope-per-packet rule keeps</summary>
    [Benchmark]
    public ValueTask ScopeOnlyAsync() => _services.CreateAsyncScope().DisposeAsync();

    public void Dispose()
    {
        _server.Dispose();
        _services.Dispose();
    }

    private sealed class BenchServer(IPacketManager packetManager, IServiceProvider services)
        : ServerBase<IConnection>(packetManager, NullLogger.Instance, services, new ServerClock(TimeProvider.System),
            HostingOptions.MODE_GAME)
    {
        protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.CompletedTask;
    }

    private sealed class ScopedDependency;

    private sealed class EmptyHandler : IGamePacketHandler<ChatIncoming>
    {
        public Task ExecuteAsync(GamePacketContext<ChatIncoming> ctx, CancellationToken token = default) =>
            Task.CompletedTask;
    }

    private sealed class ScopedHandler(ScopedDependency dependency) : IGamePacketHandler<ChatIncoming>
    {
        public Task ExecuteAsync(GamePacketContext<ChatIncoming> ctx, CancellationToken token = default) =>
            dependency is null ? Task.FromException(new InvalidOperationException()) : Task.CompletedTask;
    }
}
