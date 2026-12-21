using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using BenchmarkDotNet.Attributes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using QuantumCore;
using QuantumCore.API;
using QuantumCore.API.Core.Timekeeping;
using QuantumCore.API.Game.World;
using QuantumCore.API.Packets;
using QuantumCore.Caching;
using QuantumCore.Core.Event;
using QuantumCore.Game;
using QuantumCore.Networking;
using QuantumCore.Tests;

namespace Game.Benchmarks.Benchmarks;

/// <summary>
/// S2-01: one tick that shows <see cref="_moves"/> movements to each of <see cref="_connections"/> game connections
/// over loopback sockets. <see cref="BroadcastAsync"/>: tick after tick, each until every client has all the bytes.
/// <see cref="Paced"/>: a tick every 10 ms on one thread, as the server; its mean is the period, so read the clean-up.
/// The clean-up prints what the tick thread itself paid (the sends, without the delivery), the socket writes per tick
/// and what the clients had not got when it ended.
/// </summary>
[MemoryDiagnoser]
[SimpleJob(launchCount: 1, warmupCount: 3, iterationCount: 10)]
#pragma warning disable CA1001 // disposed in the clean-up
public class SendBenchmark
{
    private static readonly TimeSpan Period = TimeSpan.FromMilliseconds(10);

    [Params(20, 100)] public int _moves;
    [Params(50, 200)] public int _connections;

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly List<GameConnection> _servers = [];
    private readonly List<TcpClient> _clients = [];
    private readonly SemaphoreSlim _delivered = new(0);
    private readonly TickSleeper _sleeper = new(NullLogger.Instance);
    private readonly List<long> _tickTimes = new(1 << 20);
    private ServiceProvider _services = null!;
    private SimulationThread _simulation = null!;
    private CharacterMoveOut[] _packets = [];
    private long _tickBytes;
    private long _received;
    private long _nextTick;

    [GlobalSetup]
    public async Task SetupAsync()
    {
        _services = new ServiceCollection()
            .AddSingleton<SimulationThread>()
            .AddSingleton<EventSystem>()
            .AddSingleton(Substitute.For<IWorld>())
            .AddSingleton(Substitute.For<ICacheManager>())
            .AddSingleton<ILogger<GameConnection>>(NullLogger<GameConnection>.Instance)
            .AddKeyedSingleton<IPacketReader, SilentReader>(HostingOptions.MODE_GAME)
            .AddOptions()
            .Configure<HostingOptions>(HostingOptions.MODE_GAME, o =>
            {
                o.IdleTimeout = o.LoginTimeout = TimeSpan.FromHours(1);
                o.PongTimeout = TimeSpan.Zero;
            })
            .BuildServiceProvider();
        _simulation = _services.GetRequiredService<SimulationThread>();
        IServerBase core = new FakeServer(new ServerClock(TimeProvider.System));
        _packets = [.. Enumerable.Range(1, _moves).Select(i => new CharacterMoveOut { Vid = (uint)i, Duration = 100 })];
        _tickBytes = (long)_connections * _moves * _packets[0].GetSize();
        _listener.Start();
        for (var i = 0; i < _connections; i++)
        {
            var client = new TcpClient();
            await client.ConnectAsync((IPEndPoint)_listener.LocalEndpoint);
            _clients.Add(client);
            var server = ActivatorUtilities.CreateInstance<GameConnection>(_services, core,
                await _listener.AcceptTcpClientAsync());
            await server.StartAsync(CancellationToken.None);
            _servers.Add(server);
            // the handshake: the phase (2 bytes) and the handshake (13 bytes)
            await client.GetStream().ReadExactlyAsync(new byte[15]);
            _ = ReadAsync(client);
        }
    }

    private async Task ReadAsync(TcpClient client)
    {
        var buffer = new byte[64 * 1024];
        while (await client.Client.ReceiveAsync(buffer.AsMemory()) is var read and > 0)
        {
            if (Interlocked.Add(ref _received, read) % _tickBytes == 0) _delivered.Release();
        }
    }

    private void Tick()
    {
        _simulation.Enter();
        var start = Stopwatch.GetTimestamp();
        foreach (var packet in _packets)
        {
            foreach (var server in _servers) server.Send(packet);
        }

        _simulation.SendUnsent();
        _tickTimes.Add(Stopwatch.GetTimestamp() - start);
    }

    [Benchmark]
    public Task BroadcastAsync()
    {
        Tick();
        return _delivered.WaitAsync();
    }

    [Benchmark]
    public void Paced()
    {
        var now = Stopwatch.GetTimestamp();
        if (_nextTick > now) _sleeper.Sleep(Stopwatch.GetElapsedTime(now, _nextTick));
        else _nextTick = now;
        _nextTick += (long)(Period.TotalSeconds * Stopwatch.Frequency);
        Tick();
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        var missing = _tickTimes.Count * _tickBytes - Interlocked.Read(ref _received);
        var ticks = _tickTimes.Count;
        _tickTimes.RemoveRange(0, ticks / 10); // the first ones, not yet compiled at full speed
        var mean = _tickTimes.Average();
        _tickTimes.Sort();
        Console.WriteLine($"// moves {_moves}, connections {_connections}: tick thread mean {Us(mean):F1} us, median " +
                          $"{Us(_tickTimes[_tickTimes.Count / 2]):F1} us, p99 {Us(_tickTimes[_tickTimes.Count * 99 / 100]):F1} us; " +
                          $"socket writes {(double)(_servers.Sum(x => x.SocketWrites) - 2 * _connections) / ticks:F1}/tick; " +
                          $"not delivered at the end {(double)missing / _tickBytes:F1} ticks ({ticks} ticks)");
        foreach (var server in _servers) server.Close();
        foreach (var client in _clients) client.Dispose();
        _listener.Dispose();
        _sleeper.Dispose();
        _services.Dispose();
    }

    private static double Us(double ticks) => ticks / Stopwatch.Frequency * 1e6;

    /// <summary>The clients of this benchmark send nothing</summary>
    private sealed class SilentReader : IPacketReader
    {
        public async IAsyncEnumerable<object> EnumerateAsync(Stream stream,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token = default)
        {
            await Task.Delay(Timeout.Infinite, token);
            yield break;
        }
    }
}
