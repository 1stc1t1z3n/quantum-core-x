using System.Buffers;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Sockets;
using QuantumCore.API.Packets;
using QuantumCore.Core.Packets;
using QuantumCore.Networking;

namespace QuantumCore.HeadlessClient;

/// <summary>
/// One TCP connection to the auth or game server, seen from the client side: it writes the packets the server
/// reads (<see cref="EDirection.INCOMING"/>) and reads the ones it writes (<see cref="EDirection.OUTGOING"/>).
/// Answers the handshake and the ping by itself; everything else lands in an inbox for <see cref="WaitForAsync{T}"/>.
/// </summary>
public sealed class PacketConnection : IAsyncDisposable
{
    /// <summary>
    /// The server sends a Ping every few seconds and a second one right after each Pong, as an acknowledgement
    /// (see <c>PongHandler</c>). Answering that one too would loop, so a Ping right after a Pong is not answered.
    /// </summary>
    internal static readonly TimeSpan PingAckWindow = TimeSpan.FromSeconds(1);

    private const int MaxInbox = 1024;

    private readonly TcpClient _tcp = new() { NoDelay = true };
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly CancellationTokenSource _cts = new();
    private readonly List<object> _inbox = [];
    private readonly List<(Func<object, bool> Match, TaskCompletionSource<object> Tcs)>
        _waiters = [];

    private readonly IPacketReader _reader;
    private readonly Action<PacketConnection, bool, object> _log;
    private NetworkStream? _stream;
    private Task _readLoop = Task.CompletedTask;
    private Exception? _closedBecause;
    private long _lastPong;
    private int _disposed;

    public string Name { get; }

    /// <summary>False: a client that keeps sending but never answers the Ping (anti-cheat tests, S1-138)</summary>
    public bool AnswerPings { get; set; } = true;

    private PacketConnection(string name, IPacketReader reader, Action<PacketConnection, bool, object> log)
    {
        Name = name;
        _reader = reader;
        _log = log;
    }

    /// <param name="name">Label used in the packet log, e.g. "auth" or "game"</param>
    /// <param name="endpoint">Server endpoint</param>
    /// <param name="reader">Reader for the packets the server sends</param>
    /// <param name="log">Called for every packet: (connection, sent, packet)</param>
    /// <param name="timeout">Connect timeout</param>
    /// <param name="cancellationToken"></param>
    public static async Task<PacketConnection> ConnectAsync(string name, IPEndPoint endpoint, IPacketReader reader,
        Action<PacketConnection, bool, object> log, TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(log);
        var connection = new PacketConnection(name, reader, log);
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(timeout);
            await connection._tcp.ConnectAsync(endpoint, cts.Token);
            connection._stream = connection._tcp.GetStream();
            connection._readLoop = Task.Run(connection.ReadLoopAsync, CancellationToken.None);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    public async Task SendAsync<T>(T packet, CancellationToken cancellationToken = default)
        where T : IPacketSerializable
    {
        ArgumentNullException.ThrowIfNull(packet);
        var stream = _stream ?? throw new InvalidOperationException("Not connected");
        // GetSize() and Serialize() already include the trailing sequence byte for Sequence = true packets.
        // Our server reads that byte and ignores its value, so it stays 0.
        var size = packet.GetSize();
        var bytes = ArrayPool<byte>.Shared.Rent(size);
        try
        {
            Array.Clear(bytes, 0, size);
            packet.Serialize(bytes);
            await _sendLock.WaitAsync(cancellationToken);
            try
            {
                await stream.WriteAsync(bytes.AsMemory(0, size), cancellationToken);
                _log(this, true, packet);
            }
            finally
            {
                _sendLock.Release();
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(bytes);
        }
    }

    /// <summary>Bytes as they are, for packets we do not define (not logged)</summary>
    internal async Task SendRawAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken = default)
    {
        var stream = _stream ?? throw new InvalidOperationException("Not connected");
        await _sendLock.WaitAsync(cancellationToken);
        try
        {
            await stream.WriteAsync(bytes, cancellationToken);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    /// <summary>
    /// Returns the first received packet of type <typeparamref name="T"/> that matches <paramref name="predicate"/>
    /// and was not returned before, waiting up to <paramref name="timeout"/> for it.
    /// </summary>
    public async Task<T> WaitForAsync<T>(Func<T, bool>? predicate, TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        bool Match(object p) => p is T t && (predicate?.Invoke(t) ?? true);

        var tcs = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_inbox)
        {
            var index = _inbox.FindIndex(Match);
            if (index >= 0)
            {
                var found = _inbox[index];
                _inbox.RemoveAt(index);
                return (T)found;
            }

            if (_closedBecause is not null)
            {
                throw new IOException($"Connection {Name} is closed", _closedBecause);
            }

            _waiters.Add((Match, tcs));
        }

        try
        {
            return (T)await tcs.Task.WaitAsync(timeout, cancellationToken);
        }
        catch (TimeoutException e)
        {
            throw new TimeoutException($"No {typeof(T).Name} on {Name} within {timeout.TotalSeconds:0.#} s", e);
        }
        finally
        {
            lock (_inbox)
            {
                _waiters.RemoveAll(x => x.Tcs == tcs);
            }
        }
    }

    /// <summary>
    /// Takes the first received packet of type <typeparamref name="T"/> that matches <paramref name="predicate"/>,
    /// without waiting: false if there is none yet. For a bot that reads what came in between its own steps.
    /// </summary>
    public bool TryTake<T>(Func<T, bool>? predicate, [MaybeNullWhen(false)] out T packet)
    {
        lock (_inbox)
        {
            var index = _inbox.FindIndex(p => p is T t && (predicate?.Invoke(t) ?? true));
            if (index < 0)
            {
                packet = default;
                return false;
            }

            packet = (T)_inbox[index];
            _inbox.RemoveAt(index);
            return true;
        }
    }

    private async Task ReadLoopAsync()
    {
        Exception reason = new IOException("Connection closed by the server");
        try
        {
            await foreach (var obj in _reader.EnumerateAsync(_stream!, _cts.Token))
            {
                _log(this, false, obj);
                switch (obj)
                {
                    case GcHandshake handshake:
                        await SendAsync(AnswerHandshake(handshake), _cts.Token);
                        break;
                    case Ping:
                        if (AnswerPings && ShouldAnswerPing())
                        {
                            await SendAsync(new Pong(), _cts.Token);
                        }

                        break;
                    default:
                        Deliver(obj);
                        break;
                }
            }
        }
        catch (Exception e)
        {
            reason = e;
        }

        lock (_inbox)
        {
            _closedBecause = reason;
            foreach (var waiter in _waiters)
            {
                waiter.Tcs.TrySetException(new IOException($"Connection {Name} is closed", reason));
            }
        }
    }

    /// <summary>
    /// Time sync as the server checks it in <c>Connection.HandleHandshake</c>: it accepts the answer when
    /// <c>uptime - (Time + Delta)</c> is between 0 and 50 ms, otherwise it sends a new Delta (half the round trip).
    /// The server's Time is from when it sent the packet, so the client's guess of the server time now is
    /// Time + Delta, and the answer needs another Delta to get back.
    /// </summary>
    internal static GcHandshake AnswerHandshake(GcHandshake handshake) =>
        new(handshake.Handshake, handshake.Time + handshake.Delta, handshake.Delta);

    internal bool ShouldAnswerPing()
    {
        var now = Stopwatch.GetTimestamp();
        var last = Interlocked.Read(ref _lastPong);
        if (last != 0 && Stopwatch.GetElapsedTime(last, now) < PingAckWindow)
        {
            return false;
        }

        Interlocked.Exchange(ref _lastPong, now);
        return true;
    }

    private void Deliver(object packet)
    {
        lock (_inbox)
        {
            var index = _waiters.FindIndex(x => x.Match(packet));
            if (index >= 0)
            {
                var waiter = _waiters[index];
                _waiters.RemoveAt(index);
                waiter.Tcs.TrySetResult(packet);
                return;
            }

            // ponytail: oldest packets nobody waited for are dropped; the packet log still has them
            if (_inbox.Count >= MaxInbox)
            {
                _inbox.RemoveAt(0);
            }

            _inbox.Add(packet);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        await _cts.CancelAsync();
        _tcp.Dispose();
        // the read loop catches everything and records why it ended
#pragma warning disable VSTHRD003 // the loop was started by this instance
        await _readLoop;
#pragma warning restore VSTHRD003
        _cts.Dispose();
        _sendLock.Dispose();
    }
}
