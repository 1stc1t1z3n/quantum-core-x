using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using BenchmarkDotNet.Attributes;
using Microsoft.Extensions.Logging.Abstractions;
using QuantumCore;
using QuantumCore.API.Core.Timekeeping;
using QuantumCore.API.Packets;
using QuantumCore.Core.Networking;
using QuantumCore.Networking;

namespace Game.Benchmarks.Benchmarks;

/// <summary>
/// S2-01: one tick that shows <see cref="_moves"/> movements to each of <see cref="_connections"/> connections over
/// loopback sockets, until every client has all the bytes. The clean-up prints what the tick thread itself paid (the
/// sends, without the delivery) and the socket writes per tick.
/// </summary>
[MemoryDiagnoser]
[SimpleJob(launchCount: 1, warmupCount: 3, iterationCount: 10)]
#pragma warning disable CA1001 // disposed in the clean-up
public class SendBenchmark
{
    [Params(20, 100)] public int _moves;
    [Params(50, 200)] public int _connections;

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly List<BenchConnection> _servers = [];
    private readonly List<TcpClient> _clients = [];
    private readonly SemaphoreSlim _delivered = new(0);
    private CharacterMoveOut[] _packets = [];
    private long _tickBytes;
    private long _received;
    private long _ticks;
    private long _tickTime;

    [GlobalSetup]
    public async Task SetupAsync()
    {
        _packets = [.. Enumerable.Range(1, _moves).Select(i => new CharacterMoveOut { Vid = (uint)i, Duration = 100 })];
        _listener.Start();
        for (var i = 0; i < _connections; i++)
        {
            var client = new TcpClient();
            await client.ConnectAsync((IPEndPoint)_listener.LocalEndpoint);
            _clients.Add(client);
            var server = new BenchConnection();
            server.Init(await _listener.AcceptTcpClientAsync());
            await server.StartAsync(CancellationToken.None);
            _servers.Add(server);
            // the handshake: the phase (2 bytes) and the handshake (13 bytes)
            await client.GetStream().ReadExactlyAsync(new byte[15]);
            server.StartTicking();
            _ = ReadAsync(client);
        }

        _tickBytes = (long)_connections * _moves * _packets[0].GetSize();
    }

    private async Task ReadAsync(TcpClient client)
    {
        var buffer = new byte[64 * 1024];
        while (await client.Client.ReceiveAsync(buffer.AsMemory()) is var read and > 0)
        {
            if (Interlocked.Add(ref _received, read) % _tickBytes == 0) _delivered.Release();
        }
    }

    [Benchmark]
    public Task BroadcastAsync()
    {
        var start = Stopwatch.GetTimestamp();
        foreach (var packet in _packets)
        {
            foreach (var server in _servers) server.Send(packet);
        }

        foreach (var server in _servers) server.EndTick();
        _tickTime += Stopwatch.GetTimestamp() - start;
        _ticks++;
        return _delivered.WaitAsync();
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        Console.WriteLine($"// moves {_moves}, connections {_connections}: tick thread " +
                          $"{(double)_tickTime / _ticks / Stopwatch.Frequency * 1e6:F1} us/tick, socket writes " +
                          $"{(double)(_servers.Sum(x => x.SocketWrites) - 2 * _connections) / _ticks:F1}/tick ({_ticks} ticks)");
        foreach (var server in _servers) server.Close();
        foreach (var client in _clients) client.Dispose();
        _listener.Dispose();
    }

    private sealed class BenchConnection()
        : Connection(NullLogger.Instance, new SilentReader(), new HostingOptions
        {
            IdleTimeout = TimeSpan.FromHours(1), LoginTimeout = TimeSpan.FromHours(1), PongTimeout = TimeSpan.Zero
        })
    {
        private readonly ServerClock _clock = new(TimeProvider.System);

        private bool _ticking; // the handshake leaves at once

        public void EndTick() => FlushTick();
        public void StartTicking() => _ticking = true;
        protected override bool FlushesWithTheTick() => _ticking;

        protected override void OnHandshakeFinished()
        {
        }

        protected override Task OnCloseAsync(bool expected = true) => Task.CompletedTask;
        protected override Task OnReceiveAsync(IPacketSerializable packet) => Task.CompletedTask;
        protected override ServerClock GetClock() => _clock;
    }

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
