using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Reflection;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using QuantumCore.API;
using QuantumCore.API.Core.Timekeeping;
using QuantumCore.API.Game.Types;
using QuantumCore.API.PluginTypes;
using QuantumCore.Networking;

namespace QuantumCore.Core.Networking;

public abstract class ServerBase<T> : BackgroundService, IServerBase
    where T : IConnection
{
    private readonly ILogger _logger;
    protected IPacketManager PacketManager { get; }
    private readonly List<Func<IConnection, bool>> _connectionListeners = [];
    protected ConcurrentDictionary<Guid, IConnection> Connections { get; } = new();
    private readonly CancellationTokenSource _stoppingToken = new();
    protected TcpListener Listener { get; }

    private readonly IServiceProvider _serviceProvider;
    private readonly string _serverMode;
    protected IServiceScope Scope { get; }

    // Packet type -> bit per EPhase in which its handler runs / is ignored (PacketPhaseAttribute), built at startup
    private readonly FrozenDictionary<Type, (ulong Accepted, ulong Ignored)> _phases;
    private long _outOfPhaseCount;
    private long _outOfPhaseLastLog;
    private long _noHandlerCount;
    private long _noHandlerLastLog;
    private long _handlerErrorCount;
    private long _handlerErrorLastLog;
    private readonly ConnectionLimiter _perIp;
    private long _overLimitCount;
    private long _overLimitLastLog;

    public ServerClock Clock { get; }
    public ushort Port { get; }
    public IPAddress IpAddress { get; }
    public IPAddress AdvertisedIpAddress { get; }

    private readonly TaskCompletionSource _listening = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <inheritdoc />
    // the task is completed by this same instance, when it starts listening
#pragma warning disable VSTHRD003
    public Task Listening => _listening.Task;
#pragma warning restore VSTHRD003

    protected ServerBase(IPacketManager packetManager, ILogger logger,
        IServiceProvider serviceProvider, ServerClock clock, string mode)
    {
        ArgumentNullException.ThrowIfNull(packetManager);
        _logger = logger;
        _serviceProvider = serviceProvider;
        _serverMode = mode;
        PacketManager = packetManager;
        Scope = serviceProvider.CreateScope();
        var hostingOptions = Scope.ServiceProvider.GetRequiredService<IOptionsSnapshot<HostingOptions>>().Get(mode);
        Port = hostingOptions.Port;

        // Start server timer
        Clock = clock;
        var desiredIpAddress = IPAddress.TryParse(hostingOptions.IpAddress, out var ipAddress)
            ? ipAddress
            : IPAddress.Loopback;
        IpAddress = desiredIpAddress;
        AdvertisedIpAddress = IPAddress.TryParse(hostingOptions.AdvertisedIpAddress, out var advertisedIp)
            ? advertisedIp
            : IpAddress;
        Listener = new TcpListener(IpAddress, Port);
        _perIp = new ConnectionLimiter(hostingOptions.MaxConnectionsPerIp);
        _ = hostingOptions.PacketLimits.HeaderLimits(); // S2-35: a bad header key fails the start, not each connection
        _phases = packetManager.Packets
            .Where(x => x.PacketHandlerType is not null)
            .ToFrozenDictionary(x => x.PacketType, GetPhases);
    }

    private static (ulong Accepted, ulong Ignored) GetPhases(PacketInfo info)
    {
        // A plugin that replaces e.g. TokenLoginHandler without [PacketPhase] keeps the phases of the replaced one
        var attribute = info.PacketHandlerType!.GetCustomAttribute<PacketPhaseAttribute>() ??
                        info.ReplacedHandlerTypes.Select(x => x.GetCustomAttribute<PacketPhaseAttribute>())
                            .LastOrDefault(x => x is not null);
        return (Mask(attribute?.Phases ?? [EPhase.GAME]), Mask(attribute?.IgnoredIn ?? []));

        static ulong Mask(EPhase[] phases) => phases.Aggregate(0UL, (mask, phase) => mask | (1UL << (int)phase));
    }

    public void RemoveConnection(IConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        Connections.Remove(connection.Id, out _);
    }

    /// <summary>Each accepted connection runs on its own, off the accept loop</summary>
    private void OnClientAccepted(TcpClient client) => _ = Task.Run(async () =>
    {
        try
        {
            await RunAsync(client);
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Failed to accept TCP connection");
        }
    });

    /// <summary>One connection from accept to its end, within the per-IP limit (S1-84): over it the socket closes
    /// before anything is allocated for it; within it the slot is given back however the connection ends (closed
    /// by either side, a read error, a timeout, a kick) or fails to start</summary>
    private async Task RunAsync(TcpClient client)
    {
        IPAddress ip;
        try
        {
            ip = ((IPEndPoint)client.Client.RemoteEndPoint!).Address;
        }
        catch (Exception)
        {
            client.Dispose(); // gone before we looked (reset, or the socket already disposed)
            return;
        }

        if (!_perIp.TryAcquire(ip))
        {
            client.Dispose();
            var count = Interlocked.Increment(ref _overLimitCount);
            if (ShouldLog(ref _overLimitLastLog))
            {
                _logger.LogWarning("Refused a connection from {RemoteIp}: over the limit per IP ({Count} since start)",
                    ip, count);
            }

            return;
        }

        try
        {
            // will dispose once connection finished executing (canceled or disconnect)
            await using var scope = _serviceProvider.CreateAsyncScope();

            // cannot inject tcp client here
            var connection = ActivatorUtilities.CreateInstance<T>(scope.ServiceProvider, client, this);
            Connections.TryAdd(connection.Id, connection);

            await connection.StartAsync(_stoppingToken.Token);
            if (connection.ExecuteTask is not null)
            {
                await connection.ExecuteTask.ConfigureAwait(false);
            }
        }
        finally
        {
            _perIp.Release(ip);
        }
    }

    public void RegisterNewConnectionListener(Func<IConnection, bool> listener)
    {
        _connectionListeners.Add(listener);
    }

    public async Task CallListenerAsync(IConnection connection, IPacketSerializable packet)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(packet);
        if (!PacketManager.TryGetPacketInfo(packet, out var details) || details.PacketHandlerType is null)
        {
            var count = Interlocked.Increment(ref _noHandlerCount);
            if (ShouldLog(ref _noHandlerLastLog))
            {
                _logger.LogWarning("Could not find a handler for packet {PacketType} ({Count} since start)",
                    packet.GetType().Name, count);
            }

            return;
        }

        var phaseBit = 1UL << (int)connection.Phase;
        var phases = _phases.GetValueOrDefault(details.PacketType);
        if ((phases.Accepted & phaseBit) == 0)
        {
            if ((phases.Ignored & phaseBit) == 0)
            {
                RejectOutOfPhase(connection, details.PacketType);
            }

            return;
        }

        object context;
        if (_serverMode == HostingOptions.MODE_GAME)
        {
            context = GetGameContextPacket(connection, packet, details.PacketType);
        }
        else if (_serverMode == HostingOptions.MODE_AUTH)
        {
            context = GetAuthContextPacket(connection, packet, details.PacketType);
        }
        else
        {
            throw new ArgumentException("Unknown server mode");
        }

        try
        {
            await using var scope = _serviceProvider.CreateAsyncScope();

            var packetHandler = ActivatorUtilities.CreateInstance(scope.ServiceProvider, details.PacketHandlerType);
            var handlerExecuteMethod = details.PacketHandlerType.GetMethod("ExecuteAsync")!;
            await (Task) handlerExecuteMethod.Invoke(packetHandler, [context, new CancellationToken()])!;
        }
        catch (Exception e)
        {
            // The packet was read whole, so the stream is still in sync: drop this request and keep the
            // connection (SEC-07). A handler that must end the connection closes it itself.
            var count = Interlocked.Increment(ref _handlerErrorCount);
            if (ShouldLog(ref _handlerErrorLastLog))
            {
                _logger.LogError(e, "Handler {HandlerType} failed on connection {ConnectionId} ({Count} since start)",
                    details.PacketHandlerType.Name, connection.Id, count);
            }
        }
    }

    /// <summary>
    /// Before login there is no session to keep: anything but login traffic is a bot, so the connection closes
    /// (SEC-16). After login the real client can still have packets in flight across a phase change (moves after
    /// /phase_select, for example): dropped (SEC-15). Logged at most once a second, without payload.
    /// </summary>
    private void RejectOutOfPhase(IConnection connection, Type packetType)
    {
        var phase = connection.Phase;
        var count = Interlocked.Increment(ref _outOfPhaseCount);
        if (ShouldLog(ref _outOfPhaseLastLog))
        {
            _logger.LogWarning(
                "Packet {PacketType} out of phase {Phase} on connection {ConnectionId} ({Count} since start)",
                packetType.Name, phase, connection.Id, count);
        }

        if (phase is EPhase.UNKNOWN or EPhase.HANDSHAKE or EPhase.LOGIN or EPhase.AUTH)
        {
            connection.Close();
        }
    }

    /// <summary>At most once a second per kind of warning, from any connection</summary>
    private static bool ShouldLog(ref long lastLog)
    {
        var now = Environment.TickCount64;
        var last = Interlocked.Read(ref lastLog);
        return now - last >= 1000 && Interlocked.CompareExchange(ref lastLog, now, last) == last;
    }

    private static object GetGameContextPacket(IConnection connection, object packet, Type packetType)
    {
        // TODO caching
        var contextPacketProperty = typeof(GamePacketContext<>).MakeGenericType(packetType)
            .GetProperty(nameof(GamePacketContext<>.Packet))!;
        var contextConnectionProperty = typeof(GamePacketContext<>).MakeGenericType(packetType)
            .GetProperty(nameof(GamePacketContext<>.Connection))!;

        var context = Activator.CreateInstance(typeof(GamePacketContext<>).MakeGenericType(packetType))!;
        contextPacketProperty.SetValue(context, packet);
        contextConnectionProperty.SetValue(context, connection);
        return context;
    }

    private static object GetAuthContextPacket(IConnection connection, object packet, Type packetType)
    {
        // TODO caching
        var contextPacketProperty = typeof(AuthPacketContext<>).MakeGenericType(packetType)
            .GetProperty(nameof(AuthPacketContext<>.Packet))!;
        var contextConnectionProperty = typeof(AuthPacketContext<>).MakeGenericType(packetType)
            .GetProperty(nameof(AuthPacketContext<>.Connection))!;

        var context = Activator.CreateInstance(typeof(AuthPacketContext<>).MakeGenericType(packetType))!;
        contextPacketProperty.SetValue(context, packet);
        contextConnectionProperty.SetValue(context, connection);
        return context;
    }

    public void CallConnectionListener(IConnection connection)
    {
        foreach (var listener in _connectionListeners) listener(connection);
    }

    /// <summary>
    /// Opens the port. Each server calls it once from ExecuteAsync, when it is ready for connections (the game
    /// server only after the world is loaded).
    /// </summary>
    protected void StartListening()
    {
        Listener.Start();
        _ = new AcceptLoop(Listener.AcceptTcpClientAsync, OnClientAccepted, _logger).RunAsync(_stoppingToken.Token);
        _listening.TrySetResult();

        _logger.LogInformation("Start listening for connections on {IP}:{Port} ({Mode})", IpAddress, Port,
            _serverMode);
    }

    public async override Task StopAsync(CancellationToken cancellationToken)
    {
        await _stoppingToken.CancelAsync();
        await base.StopAsync(cancellationToken);

        // Every open connection saves its player in OnCloseAsync: wait for those saves here, before the host stops
        // the write-behind queue (registered before the servers, so it stops after them) and disposes the services
        var closing = Connections.Values.OfType<Connection>().Select(x =>
        {
            x.Close(false); // no-op when the cancelled read loop already closed it
            return x.Closing;
        }).ToArray();
        try
        {
            // a save stuck on a dead database must not hold the shutdown for the whole host timeout
            await Task.WhenAll(closing).WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
        }
        catch (Exception e) when (e is TimeoutException ||
                                  (e is OperationCanceledException && cancellationToken.IsCancellationRequested))
        {
            _logger.LogWarning("Stopped before {Count} connections finished closing (their players may not be saved)",
                closing.Count(x => !x.IsCompleted));
        }

        _stoppingToken.Dispose();
        Scope.Dispose();
    }

    public override void Dispose()
    {
        GC.SuppressFinalize(this);
        base.Dispose();
        _stoppingToken.Dispose();
    }
}