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

namespace QuantumCore.Core.Networking;

public abstract class Connection : BackgroundService, IConnection
{
    private readonly ILogger _logger;
    private readonly ConcurrentQueue<object> _packetsToSend = new();
    private readonly IPacketReader _packetReader;

    private TcpClient? _client;
    private Stream? _stream;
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
        Id = Guid.NewGuid();
    }

    public void Init(TcpClient client)
    {
        _client = client;
        BoundIpAddress = ((IPEndPoint) _client.Client.LocalEndPoint!).Address;
        var remote = ((IPEndPoint) _client.Client.RemoteEndPoint!).Address;
        // A dual-stack listener reports IPv4 clients as ::ffff:a.b.c.d; auth and game must compare the same form
        RemoteIpAddress = remote.IsIPv4MappedToIPv6 ? remote.MapToIPv4() : remote;
        _cts = new CancellationTokenSource();
        _ = Task.Factory.StartNew(SendPacketsWhenAvailableAsync, _cts.Token, TaskCreationOptions.LongRunning,
            TaskScheduler.Current);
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
                    if (verdict == PacketVerdict.Close) break; // closes after the loop
                    if (verdict == PacketVerdict.Drop) continue;
                }

                if (packet is SkippedPacket) continue; // SEC-04: read past, counted above, nothing to handle

                // _logger.LogDebug(" IN: {Type} {Data}", packet.GetType(), JsonSerializer.Serialize(packet));
                await OnReceiveAsync((IPacketSerializable) packet);
            }
        }
        catch (IOException e)
        {
            _logger.LogDebug(e, "Connection was closed. Probably by the other party");
            Close(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown, don't log as error
            Close(false);
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Failed to read from stream");
            Close(false);
        }

        Close(false);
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
    /// </summary>
    public void Close(bool expected = true)
    {
        if (Interlocked.Exchange(ref _closed, 1) == 1) return;

        _cts?.Cancel();
        _client?.Close();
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

    public void Send<T>(T packet) where T : IPacketSerializable
    {
        _packetsToSend.Enqueue(packet);
    }

    private async Task SendPacketsWhenAvailableAsync()
    {
        if (_client?.Connected != true)
        {
            _logger.LogWarning("Tried to send data to a closed connection");
            return;
        }

        while (_cts?.IsCancellationRequested != true)
        {
            try
            {
                if (_packetsToSend.TryDequeue(out var obj))
                {
                    var packet = (IPacketSerializable) obj;
                    var size = packet.GetSize();
                    var bytes = ArrayPool<byte>.Shared.Rent(size);
                    Array.Clear(bytes, 0, size);
                    packet.Serialize(bytes);
                    var bytesToSend = bytes.AsMemory(0, size);

                    try
                    {
                        if (_stream is null)
                        {
                            if (_cts is not null)
                            {
                                await _cts.CancelAsync();
                            }

                            _logger.LogCritical("Stream unexpectedly became null. This shouldn't happen");
                            break;
                        }

                        await _stream.WriteAsync(bytesToSend).ConfigureAwait(false);
                        await _stream.FlushAsync().ConfigureAwait(false);
                    }
                    catch (Exception e)
                    {
                        _logger.LogError(e, "Failed to send packet");
                    }

                    if (_logger.IsEnabled(LogLevel.Debug) && packet is ISensitivePacket)
                    {
                        _logger.LogDebug("OUT: {Type} => (redacted)", packet.GetType());
                    }
                    else if (_logger.IsEnabled(LogLevel.Debug))
                    {
                        _logger.LogDebug("OUT: {Type} => {Packet} (0x{Bytes})", packet.GetType(),
#pragma warning disable VSTHRD103 // use async overload - doesn't work here
                            JsonSerializer.Serialize(obj),
#pragma warning restore VSTHRD103
                            string.Join("", bytesToSend.ToArray().Select(x => x.ToString("X2"))));
                    }

                    ArrayPool<byte>.Shared.Return(bytes);
                }
                else
                {
                    await Task.Delay(1).ConfigureAwait(false); // wait at least 1ms
                }
            }
            catch (SocketException)
            {
                // connection closed. Ignore
                break;
            }
            catch (IOException)
            {
                // broken pipe / connection reset. Ignore
                break;
            }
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