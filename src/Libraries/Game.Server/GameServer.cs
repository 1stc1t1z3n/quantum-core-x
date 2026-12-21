using System.Collections.Immutable;
using System.Diagnostics.Metrics;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using QuantumCore.API;
using QuantumCore.API.Core.Timekeeping;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.World;
using QuantumCore.Core.Event;
using QuantumCore.Core.Networking;
using QuantumCore.Extensions;
using QuantumCore.Game.Extensions;
using QuantumCore.Networking;

namespace QuantumCore.Game;

public class GameServer : ServerBase<GameConnection>, IGameServer
{
    public static readonly Meter Meter = new Meter("QuantumCore:Game");

    /// <summary>Time spent in the fixed updates of one tick, without the sleep (Tools/QuantumCore.LoadTest)</summary>
    private readonly Histogram<double> _tickDuration =
        Meter.CreateHistogram<double>("TickDuration", "ms", "Time spent in the fixed updates of one tick");

    private readonly Histogram<double> _tickPeriod =
        Meter.CreateHistogram<double>("TickPeriod", "ms", "Time between the starts of two ticks");

    private readonly Counter<long> _ticksLate =
        Meter.CreateCounter<long>("TicksLate", description: "Ticks that started one or more periods late");

    private readonly ILogger<GameServer> _logger;
    private readonly ICommandManager _commandManager;
    private readonly SimulationThread? _simulation;
    private readonly IWorld _world;
    private readonly EventSystem _events;
    private readonly TickStats? _tickStats;
    private readonly Management.ManagementTickQueue? _managementQueue;

    private ServerTimestamp? _lastTick;

    // tick thread only: at most one "Tick failed" a second, with the count of the ones it left out
    private long _lastTickErrorLog;
    private int _suppressedTickErrors;
    private readonly TimeSpan _targetElapsedTime; // Game:TickRate
    private readonly TimeSpan _maxElapsedTime = TimeSpan.FromMilliseconds(500);

    public new ImmutableArray<IGameConnection> Connections =>
        [.. base.Connections.Values.Cast<IGameConnection>()];

    public GameServer(
        [FromKeyedServices(HostingOptions.MODE_GAME)]
        IPacketManager packetManager, ILogger<GameServer> logger,
        IServiceProvider serviceProvider, ServerClock clock,
        ICommandManager commandManager, IWorld world, EventSystem events, TickStats? tickStats = null, Management.ManagementTickQueue? managementQueue = null)
        : base(packetManager, logger, serviceProvider, clock, HostingOptions.MODE_GAME)
    {
        _logger = logger;
        _simulation = serviceProvider.GetService<SimulationThread>();
        _commandManager = commandManager;
        _world = world;
        _events = events;
        _tickStats = tickStats;
        _managementQueue = managementQueue;
        _targetElapsedTime = TimeSpan.FromSeconds(1) /
                             (serviceProvider.GetService<IOptions<GameOptions>>()?.Value ?? new GameOptions()).TickRate;
        Meter.CreateObservableGauge("Connections", () => Connections.Length);
        Meter.CreateObservableGauge("Events", () => _events.Count, description: "Currently queued events");
    }

    private ServerTimestamp? _onlinePublishedAt;

    /// <summary>Tick thread: once a second, the players in the game for the management API (which never walks the connections itself)</summary>
    private void PublishOnline(ServerTimestamp now)
    {
        if (_onlinePublishedAt is { } last && Clock.ElapsedBetween(last, now) < TimeSpan.FromSeconds(1)) return;
        _onlinePublishedAt = now;
        var ids = new List<uint>();
        foreach (var connection in base.Connections.Values)
        {
            if (connection is IGameConnection { Player: { } player }) ids.Add(player.Player.Id);
        }

        ids.Sort();
        _tickStats!.PublishOnline(new OnlineSnapshot(Clock.TimeProvider.GetUtcNow().UtcDateTime, [.. ids]));
    }

    private void Update(TickContext ctx)
    {
        _managementQueue?.Drain(); // at most MaxPerTick commands of the management API
        _events.Update(ctx);

        _world.Update(ctx);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Load game data
        var loadables = Scope.ServiceProvider.GetServices<ILoadable>().ToArray();
        _logger.LogDebug("Loading loadables: {Loadables}", loadables.Select(x => x.GetType().Name));
        await Task.WhenAll(loadables.Select(async x =>
        {
            try
            {
                await x.LoadAsync(stoppingToken);
            }
            catch (Exception e)
            {
                _logger.LogError(e,
                    "Loadable {Name} failed to load. This may or may not be an error. Please review it's error message",
                    x.GetType().Name);
            }
        }));

        await _world.InitAsync();

        // Register all default commands
        _commandManager.Register("QuantumCore.Game.Commands", Assembly.GetExecutingAssembly());
        _commandManager.Register("QuantumCore.Game.Commands.Guild", Assembly.GetExecutingAssembly());

        // Put all new connections into login phase
        RegisterNewConnectionListener(connection =>
        {
            connection.SetPhase(EPhase.LOGIN);
            return true;
        });

        StartListening();

        // The tick runs on its own thread, not on the thread pool, so a busy pool (handlers, sends, I/O) can't
        // delay it. ExecuteAsync ends when the thread does, so StopAsync waits for the last tick.
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                RunTicks(stoppingToken);
                stopped.SetResult();
            }
            catch (Exception e)
            {
                stopped.SetException(e);
            }
        }) { IsBackground = true, Name = "Game tick" };
        thread.Start();
        await stopped.Task.ConfigureAwait(false);
    }

    private void RunTicks(CancellationToken stoppingToken)
    {
        using var sleeper = new TickSleeper(_logger);
        _logger.LogInformation("Tick thread started at {Hz} Hz (high resolution timer: {HighResolution})",
            TimeSpan.FromSeconds(1) / _targetElapsedTime, sleeper.HighResolution);
        _simulation?.Enter();
        try
        {
            new TickLoop(Clock.TimeProvider, _targetElapsedTime, _maxElapsedTime, sleeper.Sleep)
                .Run(Tick, stoppingToken);
        }
        finally
        {
            _simulation?.Exit();
        }
    }

    /// <param name="delta">One period, or more when this tick is late (see <see cref="TickLoop"/>)</param>
    private void Tick(TimeSpan delta)
    {
        var start = Clock.Now;
        if (_lastTick is { } last) _tickPeriod.Record(Clock.ElapsedBetween(last, start).TotalMilliseconds);
        _lastTick = start;

        if (delta > _targetElapsedTime)
        {
            _ticksLate.Add(1);
            if (delta >= _maxElapsedTime)
                _logger.LogWarning("Server is running slow: tick {Delay}ms late, game time clamped",
                    delta.TotalMilliseconds);
        }

        try
        {
            Update(new TickContext(Clock, delta, start));
        }
        catch (Exception e)
        {
            var now = Environment.TickCount64;
            if (now - _lastTickErrorLog >= 1000)
            {
                _logger.LogError(e, "Tick failed ({Suppressed} more since the last log)", _suppressedTickErrors);
                _lastTickErrorLog = now;
                _suppressedTickErrors = 0;
            }
            else
            {
                _suppressedTickErrors++;
            }
        }

        _simulation?.SendUnsent(); // also after a failed tick: what it sent before the failure

        var tickMs = Clock.ElapsedBetween(start, Clock.Now).TotalMilliseconds;
        _tickDuration.Record(tickMs);
        _tickStats?.Record(tickMs);
        if (_tickStats is not null) PublishOnline(start);
    }
}
