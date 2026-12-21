using System.Buffers;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Core.Timekeeping;
using QuantumCore.API.Game.Types;
using QuantumCore.Core.Packets;
using QuantumCore.Core.Utils;
using QuantumCore.Extensions;
using QuantumCore.Networking;
using QuantumCore.API.Packets;
using QuantumCore.Networking.Cipher;

namespace QuantumCore.Core.Networking;

public abstract class Connection : BackgroundService, IConnection, IThreadPoolWorkItem
{
    private readonly ILogger _logger;
    /// <summary>At a close, how long the last packets may take to leave for a client that does not read</summary>
    internal TimeSpan LastSendTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>The size is the one counted for <see cref="_queuedBytes"/></summary>
    private readonly ConcurrentQueue<(object Packet, int Size)> _packetsToSend = new();
    private readonly int _maxQueuedBytes;
    private int _queuedBytes; // counted by CountQueued and not yet taken by the socket
    private int _tickBytes; // sent by the running tick, not counted yet; tick thread only
    private int _flushes; // asked for and not yet served: above 0 a writer is on its way or running
    private int _tooSlow;
    private readonly IPacketReader _packetReader;

    private TcpClient? _client;
    private Stream? _stream;

    /// <summary>ADR-005: set by the server before the connection starts when its cipher is not Off</summary>
    internal CipherNegotiator? Negotiator { get; set; }

    /// <summary>Where the buffers of the send come from; the tests swap it to see how they are given back</summary>
    internal ArrayPool<byte> SendPool { get; set; } = ArrayPool<byte>.Shared;

    private CipherStream? Cipher => _stream as CipherStream;
    private static long _cipherOffCount;
    private static long _cipherOffLastLog;
    private bool _handshakeDone;
    private bool _cipherWindowOpen = true; // nothing but the handshake and the StateCheck has come yet
    private bool _helloSeen;
    private ServerTimestamp _lastHandshakeTime;
    private CancellationTokenSource? _cts;
    private int _closed;
    private readonly TimeSpan _idleTimeout;
    private readonly TimeSpan _loginTimeout;
    private readonly TimeSpan _pongTimeout;
    private long _lastPong;
    private long _lastPongCheck;
    private readonly PacketLimitOptions _packetLimits;
    private readonly TaskCompletionSource _closing = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public IPAddress BoundIpAddress { get; private set; } = IPAddress.Any;
    public IPAddress RemoteIpAddress { get; private set; } = IPAddress.None;

    public Guid Id { get; }
    public uint Handshake { get; private set; }
    public bool Handshaking { get; private set; }
    public EPhase Phase { get; set; }

    protected Connection(ILogger logger, IPacketReader packetReader, HostingOptions hosting)
    {
        ArgumentNullException.ThrowIfNull(hosting);
        _logger = logger;
        _packetReader = packetReader;
        _idleTimeout = hosting.IdleTimeout;
        _loginTimeout = hosting.LoginTimeout;
        _pongTimeout = hosting.PongTimeout;
        _packetLimits = hosting.PacketLimits;
        _maxQueuedBytes = hosting.MaxQueuedSendBytes;
        Id = Guid.NewGuid();
    }

    public void Init(TcpClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        _client = client;
        client.NoDelay = true; // a tick is one write already: Nagle could hold a small one until the ACK of the last
        BoundIpAddress = ((IPEndPoint) _client.Client.LocalEndPoint!).Address;
        var remote = ((IPEndPoint) _client.Client.RemoteEndPoint!).Address;
        // A dual-stack listener reports IPv4 clients as ::ffff:a.b.c.d; auth and game must compare the same form
        RemoteIpAddress = remote.IsIPv4MappedToIPv6 ? remote.MapToIPv4() : remote;
        _cts = new CancellationTokenSource();
    }

    protected abstract void OnHandshakeFinished();

    protected abstract Task OnCloseAsync(bool expected = true);

    protected abstract Task OnReceiveAsync(IPacketSerializable packet);

    protected abstract ServerClock GetClock();

    /// <summary>Logged in: the <see cref="HostingOptions.LoginTimeout"/> no longer applies</summary>
    protected virtual bool LoggedIn => false;

    /// <summary>S1-138: the packet answers the Ping (the Core does not know the packets)</summary>
    protected virtual bool IsPong(object packet) => false;

    /// <summary>How often the <see cref="HostingOptions.PongTimeout"/> is checked; a check three times this late (a
    /// stopped server) restarts the count</summary>
    private TimeSpan PongCheckInterval => TimeSpan.FromTicks(Math.Min(TimeSpan.FromSeconds(5).Ticks, _pongTimeout.Ticks / 2));

    protected async override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_client is null)
        {
            _logger.LogCritical("Cannot execute when client is null");
            return;
        }

        _logger.LogInformation("New connection from {RemoteEndPoint}", _client.Client.RemoteEndPoint?.ToString());

        _stream = _client.GetStream();
        if (Negotiator is { } negotiator)
        {
            _stream = new CipherStream(_stream, onRefused: () => negotiator.Refused("record refused"));
        }

        // SEC-06: a client that announces a packet and never sends the rest, sends nothing, or stops answering the
        // Ping (every 5 s) held its connection forever, as the read waits for the bytes. Closing the connection ends
        // that read. Re-armed for each packet: no allocation.
        var time = GetClock().TimeProvider;
        using var idle = time.CreateTimer(static c => ((Connection)c!).CloseIdle(), this, _idleTimeout,
            Timeout.InfiniteTimeSpan);
        using var login = time.CreateTimer(static c => ((Connection)c!).CloseNotLoggedIn(), this, _loginTimeout,
            Timeout.InfiniteTimeSpan);
        // S1-138: the Pong is noted as it is read, before it waits for the tick (OnReceiveAsync). A tick that stops delays
        // the Ping and the read too, as it does the IdleTimeout
        using var pongCheck = _pongTimeout > TimeSpan.Zero
            ? time.CreateTimer(static c => ((Connection)c!).CheckPong(), this, PongCheckInterval, PongCheckInterval)
            : null;
        _lastPong = _lastPongCheck = time.GetTimestamp();
        var limiter = _packetLimits.Enabled ? new PacketRateLimiter(_packetLimits, time) : null;
        StartHandshake();

        try
        {
            await foreach (var packet in _packetReader.EnumerateAsync(_stream, stoppingToken))
            {
                idle.Change(_idleTimeout, Timeout.InfiniteTimeSpan);
                if (IsPong(packet)) Volatile.Write(ref _lastPong, time.GetTimestamp());
                if (limiter is not null)
                {
                    var verdict = Limit(limiter, packet);
                    if (verdict == PacketVerdict.Close) break;
                    if (verdict == PacketVerdict.Drop) continue;
                }

                // read past while the last packets leave: unread bytes at the close would reset the connection
                if (IsClosed) continue;

                if (packet is CipherHello hello)
                {
                    if (!await HandleCipherHelloAsync(hello, stoppingToken)) break;
                    continue;
                }

                if (Negotiator is { } cipher && !_helloSeen && packet is not (GcHandshake or StateCheckPacket)) // a skipped packet counts too
                {
                    _cipherWindowOpen = false;
                    if (cipher.Required)
                    {
                        cipher.Refused("a packet before the cipher");
                        break;
                    }
                }

                if (packet is SkippedPacket) continue; // SEC-04: read past, counted above, nothing to handle

                // _logger.LogDebug(" IN: {Type} {Data}", packet.GetType(), JsonSerializer.Serialize(packet));
                await OnReceiveAsync((IPacketSerializable) packet);
            }
        }
        catch (IOException e)
        {
            _logger.LogDebug(e, "Connection was closed. Probably by the other party");
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown, don't log as error
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Failed to read from stream");
        }

        // Nobody reads any more (the client's end, a flood, the shutdown): the socket ends before this task does, which
        // gives back the place in MaxConnectionsPerIp. The Close alone would leave it to the last packets, or do nothing
        // if the connection was closing already. A writer in the middle fails and ends. A graceful close does not come
        // here before its last packets left: it reads on until the writer closes the socket
        _client.Close();
        Close(false);
        // the socket is closed and what was to leave has left: the session and the buffers of the cipher go too, whichever
        // way the connection ended (a write still running finishes with an error and the last one gives them back)
        if (Cipher is { } sealedStream) await sealedStream.DisposeAsync();
    }

    /// <summary>The login of this connection is complete: its address may use the reserve of the cipher's limit for a while</summary>
    public void NoteLogin() => Negotiator?.NoteLogin(RemoteIpAddress);

    internal bool CipherReleased => Cipher?.Released ?? false;

    /// <summary>
    /// ADR-005: the hello is valid once, with the handshake done and before any packet but the handshake and the
    /// StateCheck. Handled here, on the read loop, so the reader is stopped when the cipher turns on: it does not read
    /// again until the stream decrypts. False: the connection closes.
    /// </summary>
    internal async Task<bool> HandleCipherHelloAsync(CipherHello hello, CancellationToken token)
    {
        var negotiator = Negotiator;
        if (negotiator is null)
        {
            // Off: as an unknown header, with a line in the log (at most one a second, for all connections)
            var count = Interlocked.Increment(ref _cipherOffCount);
            var now = Environment.TickCount64;
            var last = Interlocked.Read(ref _cipherOffLastLog);
            if (now - last >= 1000 && Interlocked.CompareExchange(ref _cipherOffLastLog, now, last) == last)
                _logger.LogWarning("Closing connection {Id}: it asked for the cipher and this server has it Off ({Count} since start)",
                    Id, count);
            return false;
        }

        if (_helloSeen || !_cipherWindowOpen || !_handshakeDone)
        {
            negotiator.Refused("request out of its place");
            return false;
        }

        _helloSeen = true;
        var result = await negotiator.NegotiateAsync(hello, RemoteIpAddress, token);
        if (result is not var (accept, session)) return false;
        Cipher!.EnableReading(session);
        Send(accept); // the CipherAccept in the queue is where the writer turns the cipher on: what comes after it is sealed
        return true;
    }

    /// <summary>S2-35: the limits of the connection and of the header, before any handler</summary>
    private PacketVerdict Limit(PacketRateLimiter limiter, object packet)
    {
        byte? header = _packetReader.TryGetHeader(packet, out var h) ? h : null;
        var verdict = limiter.Check(header);
        if (verdict == PacketVerdict.Close)
        {
            _logger.LogWarning("Closing connection {Id} from {RemoteIp}: over {Limit} packets a second", Id,
                RemoteIpAddress, _packetLimits.CloseAtPerSecond);
        }
        else if (verdict == PacketVerdict.Drop)
        {
            if (limiter.DroppedInWindow == 1)
            {
                // the first drop of a second only: the formatting of the header costs nothing on the normal path
                _logger.LogInformation("Dropping packets of connection {Id} from {RemoteIp}: over the limit (header {Header})",
                    Id, RemoteIpAddress, header is { } known ? $"0x{known:X2}" : "unknown");
            }

            if (Volatile.Read(ref _closed) == 0) OnPacketDropped(header); // read on until the close ends the loop
        }

        return verdict;
    }

    /// <summary>S2-35: a packet over the limits was dropped (on the read loop, before any handler)</summary>
    protected virtual void OnPacketDropped(byte? header)
    {
    }

    /// <summary>
    /// Closes once: the read loop, a handler, a command and the server shutdown can all call it, and only the first
    /// call runs <see cref="OnCloseAsync"/> (it saves the player). It ran twice before (the read loop calls Close in
    /// its catch and again after it), so two saves of one player raced with the tick disposing it.
    /// What was sent before it still reaches the client: the socket closes after it (<see cref="WriteQueuedAsync"/>),
    /// except when the read loop ends first (the client's end, a flood, the shutdown) or the client does not read.
    /// </summary>
    public void Close(bool expected = true)
    {
        if (Interlocked.Exchange(ref _closed, 1) == 1) return;

        if (_tooSlow == 1)
        {
            _client?.Close(); // it does not read: nothing to wait for
        }
        else
        {
            try
            {
                _cts?.CancelAfter(LastSendTimeout);
            }
            catch (ObjectDisposedException)
            {
                // Dispose came first and closed the socket: the logout below still has to run
            }

            Flush();
        }

        _ = RunOnCloseAsync(expected);
    }

    /// <summary><see cref="Close"/> was called: nothing sent from now on reaches the client</summary>
    public bool IsClosed => Volatile.Read(ref _closed) == 1;

    private void CloseIdle()
    {
        if (Volatile.Read(ref _closed) == 1) return;
        _logger.LogInformation("Closing connection {Id} from {RemoteIp}: no packet for {Timeout}", Id, RemoteIpAddress,
            _idleTimeout);
        Close(false);
    }

    private void CheckPong()
    {
        if (Volatile.Read(ref _closed) == 1) return;
        var time = GetClock().TimeProvider;
        var now = time.GetTimestamp();
        var sinceCheck = time.GetElapsedTime(_lastPongCheck, now);
        _lastPongCheck = now;
        if (!LoggedIn || sinceCheck > PongCheckInterval * 3)
        {
            Volatile.Write(ref _lastPong, now); // not counted: before the login (LoginTimeout), or this check ran late (the process was stopped)
            return;
        }

        if (time.GetElapsedTime(Volatile.Read(ref _lastPong), now) < _pongTimeout) return;
        _logger.LogInformation("Closing connection {Id} from {RemoteIp}: no Pong for {Timeout}", Id, RemoteIpAddress,
            _pongTimeout);
        Close(false);
    }

    private void CloseNotLoggedIn()
    {
        if (LoggedIn || Volatile.Read(ref _closed) == 1) return;
        _logger.LogInformation("Closing connection {Id} from {RemoteIp}: not logged in after {Timeout}", Id,
            RemoteIpAddress, _loginTimeout);
        Close(false);
    }

    /// <summary>Completes when <see cref="OnCloseAsync"/> of the first <see cref="Close"/> has ended (the server waits for it on shutdown)</summary>
#pragma warning disable VSTHRD003 // completed by RunOnCloseAsync of this connection, never by the awaiter
    public Task Closing => _closing.Task;
#pragma warning restore VSTHRD003

    private async Task RunOnCloseAsync(bool expected)
    {
        try
        {
            await OnCloseAsync(expected);
        }
        catch (Exception e)
        {
            // nobody awaited this before, so a failed logout save went unnoticed
            _logger.LogError(e, "Closing connection {Id} failed", Id);
        }
        finally
        {
            _closing.TrySetResult();
        }
    }

    protected virtual void Dispose(bool disposing)
    {
        if (disposing)
        {
            _client?.Dispose();
            _stream?.Dispose();
            _cts?.Dispose();
        }
    }

    public override sealed void Dispose()
    {
        Dispose(true);
        base.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Queues the packet: from any thread, in order, without waiting. It leaves at once, or with the rest of its tick
    /// (<see cref="FlushesWithTheTick"/>). A client that reads so slowly that more than
    /// <see cref="HostingOptions.MaxQueuedSendBytes"/> wait for it is disconnected.
    /// </summary>
    public void Send<T>(T packet) where T : IPacketSerializable
    {
        if (IsClosed || Volatile.Read(ref _tooSlow) == 1) return;

        int size;
        try
        {
            size = packet.GetSize();
        }
        catch (Exception e)
        {
            // a packet without its text or its list: only it is lost, not the rest of the tick that sends it
            _logger.LogError(e, "Failed to serialize {Type}", typeof(T));
            return;
        }

        if (FlushesWithTheTick())
        {
            _tickBytes += size; // counted once, when the tick ends: an atomic add per packet costs the tick more than the queue itself
            _packetsToSend.Enqueue((packet, size));
        }
        else if (CountQueued(size))
        {
            _packetsToSend.Enqueue((packet, size));
            Flush();
        }
    }

    /// <summary>True when the caller is a tick that calls <see cref="FlushTick"/> on this connection when it ends</summary>
    protected virtual bool FlushesWithTheTick() => false;

    /// <summary>The end of a tick (its thread): what it sent leaves in one write</summary>
    protected void FlushTick()
    {
        var bytes = _tickBytes;
        _tickBytes = 0;
        if (CountQueued(bytes)) Flush();
    }

    /// <summary>False, and the connection closes, when too much waits for a client that does not read</summary>
    private bool CountQueued(int size)
    {
        if (Interlocked.Add(ref _queuedBytes, size) <= _maxQueuedBytes) return true;
        // Close starts the logout: never on the caller, which can be the tick
        if (Interlocked.Exchange(ref _tooSlow, 1) == 0)
            ThreadPool.UnsafeQueueUserWorkItem(static c => c.CloseTooSlow(), this, preferLocal: false);
        return false;
    }

    /// <summary>Writes to the socket so far, for the tests and the benchmarks</summary>
    internal long SocketWrites { get; private set; }

    /// <summary>What is queued goes to the socket in one write, on the thread pool: the caller does no I/O</summary>
    private void Flush()
    {
        if (_client is not null && Interlocked.Increment(ref _flushes) == 1)
            ThreadPool.UnsafeQueueUserWorkItem(this, preferLocal: false);
    }

    void IThreadPoolWorkItem.Execute() => _ = WriteQueuedAsync();

    private void CloseTooSlow()
    {
        _logger.LogWarning("Closing connection {Id} from {RemoteIp}: over {Limit} bytes wait for a client that does not read them",
            Id, RemoteIpAddress, _maxQueuedBytes);
        Close(false);
    }

    /// <summary>
    /// The only writer of the socket while it runs (<see cref="_flushes"/>), so the bytes leave in the order of the
    /// queue: a cipher belongs here. One write per flush at most; the flushes asked for during a write share the next.
    /// </summary>
    private async Task WriteQueuedAsync()
    {
        try
        {
            int served;
            var cipherNext = false;
            do
            {
                served = Volatile.Read(ref _flushes);
                var closing = IsClosed; // before the queue is emptied: all that was sent before the close is in it
                var bytes = SendPool.Rent(Math.Max(Volatile.Read(ref _queuedBytes), 1));
                try
                {
                    var (length, counted) = SerializeQueued(ref bytes, out cipherNext);
                    if (cipherNext)
                    {
                        // the accept and the first record leave in one write; what follows is sealed
                        SocketWrites++;
                        await Cipher!.WriteAndEnableAsync(bytes.AsMemory(0, length), _cts!.Token)
                            .ConfigureAwait(false);
                    }
                    else if (length > 0)
                    {
                        SocketWrites++;
                        await (_stream ?? _client!.GetStream()).WriteAsync(bytes.AsMemory(0, length), _cts!.Token)
                            .ConfigureAwait(false);
                    }

                    Interlocked.Add(ref _queuedBytes, -counted);
                }
                finally
                {
                    // with the cipher on, what was sealed in it is plain text of the player: no copy stays in the pool
                    SendPool.Return(bytes, clearArray: Cipher?.Sealing == true);
                }

                if (closing && !cipherNext)
                {
                    _client!.Close();
                    return;
                }
                // after the accept the rest of the queue still goes; asked first, while _flushes is above 0: at 0 another
                // writer can start, and two would seal at once
            } while (cipherNext || Interlocked.Add(ref _flushes, -served) > 0);
        }
        catch (Exception e)
        {
            // _flushes stays above 0: no other writer starts
            // InvalidOperationException: the stream of a socket that is not connected any more, or disposed
            if (e is IOException or SocketException or OperationCanceledException or InvalidOperationException)
            {
                _logger.LogDebug(e, "Connection {Id} was closed while sending", Id);
            }
            else
            {
                _logger.LogError(e, "Failed to send packets");
            }

            _client!.Close();
            Close(false);
        }
    }

    /// <summary>Empties the queue into <paramref name="bytes"/>, swapped for a bigger one if it does not fit</summary>
    /// <returns>The bytes written and the ones counted in <see cref="_queuedBytes"/> for them</returns>
    private (int Length, int Counted) SerializeQueued(ref byte[] bytes, out bool cipherNext)
    {
        cipherNext = false;
        var length = 0;
        var counted = 0;
        while (_packetsToSend.TryDequeue(out var queued))
        {
            var packet = (IPacketSerializable)queued.Packet;
            counted += queued.Size;
            try
            {
                int size = packet.GetSize();
                if (bytes.Length - length < size)
                {
                    var bigger = SendPool.Rent(length + size);
                    bytes.AsSpan(0, length).CopyTo(bigger);
                    SendPool.Return(bytes, clearArray: Cipher?.Sealing == true);
                    bytes = bigger;
                }

                bytes.AsSpan(length, size).Clear();
                packet.Serialize(bytes, length);
                length += size;
                if (_logger.IsEnabled(LogLevel.Debug)) LogSent(packet, bytes.AsSpan(length - size, size));
                if (packet is CipherAccept) // read here, in the loop: a marker read before it could miss the accept of a queue that was being emptied
                {
                    cipherNext = true;
                    break;
                }
            }
            catch (Exception e)
            {
                // this packet only: the others of the batch are not to blame
                _logger.LogError(e, "Failed to serialize {Type}", packet.GetType());
            }
        }

        return (length, counted);
    }

    private void LogSent(IPacketSerializable packet, ReadOnlySpan<byte> bytes)
    {
        if (packet is ISensitivePacket or CipherAccept) // the accept: a point and a signature, nothing for a log
        {
            _logger.LogDebug("OUT: {Type} => (redacted)", packet.GetType());
        }
        else
        {
            _logger.LogDebug("OUT: {Type} => {Packet} (0x{Bytes})", packet.GetType(),
                JsonSerializer.Serialize<object>(packet), Convert.ToHexString(bytes));
        }
    }

    public void StartHandshake()
    {
        if (Handshaking)
        {
            _logger.LogDebug("Already handshaking");
            return;
        }

        // Generate random handshake and start the handshaking
        Handshake = CoreRandom.GenerateUInt32();
        Handshaking = true;
        this.SetPhase(EPhase.HANDSHAKE);
        SendHandshake(GetClock().Now, TimeSpan.Zero);
    }

    public bool HandleHandshake(GcHandshakeData handshake)
    {
        ArgumentNullException.ThrowIfNull(handshake);
        if (!Handshaking)
        {
            // We wasn't handshaking!
            _logger.LogInformation("Received handshake while not handshaking!");
            _client?.Close();
            return false;
        }

        if (handshake.Handshake != Handshake)
        {
            // We received a wrong handshake
            _logger.LogInformation("Received wrong handshake ({Handshake} != {HandshakeHandshake})", Handshake,
                handshake.Handshake);
            _client?.Close();
            return false;
        }

        var clock = GetClock();
        var nowTimestamp = clock.Now;
        var uptime = clock.ElapsedAt(nowTimestamp);
        var difference = uptime - (handshake.Time + handshake.Delta);
        if (difference >= TimeSpan.Zero && difference <= TimeSpan.FromMilliseconds(50))
        {
            // if we difference is less than or equal to 50ms the handshake is done and client time is synced enough
            _logger.LogInformation("Handshake done");
            Handshaking = false;
            _handshakeDone = true;

            OnHandshakeFinished();
        }
        else
        {
            // calculate new delta
            var delta = (uptime - handshake.Time) / 2;
            if (delta < TimeSpan.Zero)
            {
                delta = (clock.ElapsedAt(nowTimestamp) - clock.ElapsedAt(_lastHandshakeTime)) / 2;
                _logger.LogDebug("Delta is too low, retry with last send time");
            }

            SendHandshake(nowTimestamp, delta);
        }

        return true;
    }

    private void SendHandshake(ServerTimestamp time, TimeSpan delta)
    {
        _lastHandshakeTime = time;
        var uptime = GetClock().ElapsedAt(time);
        Send(new GcHandshake(Handshake, (uint) uptime.TotalMilliseconds, (uint) delta.TotalMilliseconds));
    }
}