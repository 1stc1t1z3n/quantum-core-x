using System.Net;
using System.Net.Sockets;
using BenchmarkDotNet.Attributes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Packets;
using QuantumCore.Networking;

namespace Game.Benchmarks.Benchmarks;

/// <summary>
/// S2-01: the packets of one client over a loopback socket, from its write until the reader has handed them all out:
/// movements that arrive together, a movement alone and a chat line alone. Everything is per packet; the clean-up
/// prints the reads of the socket.
/// </summary>
[MemoryDiagnoser]
[SimpleJob(launchCount: 1, warmupCount: 3, iterationCount: 10)]
#pragma warning disable CA1001 // disposed in the clean-up
public class ReadBenchmark
{
    private const int Together = 64;

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly TcpClient _client = new() { NoDelay = true };
    private readonly SemaphoreSlim _delivered = new(0);
    private readonly byte[] _move = Bytes(new CharacterMove { PositionX = 1000, PositionY = 2000, Time = 3 });

    private readonly byte[] _chat = Bytes(new ChatIncoming
        { MessageType = ChatMessageType.NORMAL, Message = "Player : anyone for the devils tower?" });

    private byte[] _moves = [];
    private CountingStream _stream = null!;
    private Task _reading = null!;
    private int _expected = 1;
    private long _packets;

    [GlobalSetup]
    public async Task SetupAsync()
    {
        _moves = [.. Enumerable.Repeat(_move, Together).SelectMany(x => x)];
        _listener.Start();
        await _client.ConnectAsync((IPEndPoint)_listener.LocalEndpoint);
        _stream = new CountingStream((await _listener.AcceptTcpClientAsync()).GetStream());
        var services = new ServiceCollection()
            .AddKeyedSingleton<IPacketManager>("read", new PacketManager(NullLogger<PacketManager>.Instance,
                [typeof(CharacterMove), typeof(ChatIncoming)]))
            .BuildServiceProvider();
        _reading = ReadAsync(new PacketReader("read", NullLogger<PacketReader>.Instance,
            new ConfigurationBuilder().Build(), services));
    }

    private async Task ReadAsync(PacketReader reader)
    {
        var left = 0;
        await foreach (var _ in reader.EnumerateAsync(_stream))
        {
            _packets++;
            if (left == 0) left = _expected;
            if (--left == 0) _delivered.Release();
        }
    }

    private Task SendAsync(byte[] bytes, int packets)
    {
        _expected = packets;
        _client.Client.Send(bytes);
        return _delivered.WaitAsync();
    }

    [Benchmark(OperationsPerInvoke = Together)]
    public Task Moves_TogetherAsync() => SendAsync(_moves, Together);

    [Benchmark]
    public Task Move_AloneAsync() => SendAsync(_move, 1);

    [Benchmark]
    public Task Chat_AloneAsync() => SendAsync(_chat, 1);

    [GlobalCleanup]
    public async Task CleanupAsync()
    {
        Console.WriteLine($"// {(double)_stream.Reads / _packets:F3} socket reads per packet ({_packets} packets)");
        _client.Dispose();
#pragma warning disable VSTHRD003 // started by the set-up of this instance
        await _reading;
#pragma warning restore VSTHRD003
        await _stream.DisposeAsync();
        _listener.Dispose();
        _delivered.Dispose();
    }

    private static byte[] Bytes(IPacketSerializable packet)
    {
        var bytes = new byte[packet.GetSize()];
        packet.Serialize(bytes);
        return bytes;
    }

    /// <summary>Each read of a NetworkStream is one receive of the socket</summary>
    private sealed class CountingStream(NetworkStream inner) : Stream
    {
        public long Reads { get; private set; }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Reads++;
            return inner.ReadAsync(buffer, cancellationToken);
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
