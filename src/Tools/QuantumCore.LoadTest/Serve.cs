using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using QuantumCore.API;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.Auth.Persistence;
using QuantumCore.Game;
using QuantumCore.Game.World;
using QuantumCore.Single;

namespace QuantumCore.LoadTest;

/// <summary>
/// The Single server like the in-process server of Tests/E2E (Development, SQLite in a temp folder, in-memory
/// cache, one map, the one-entry protos of the tests), plus the accounts of the bots, the monsters and the shop of
/// the scenario (S2-29) and the tick metrics of <see cref="GameServer.Meter"/>.
/// Prints "READY authPort gamePort", then reads MARK (start of a new window) and STOP from stdin and prints
/// "RESULT json".
/// </summary>
internal static class Serve
{
    private const string MapName = "metin2_map_a1";

    /// <summary>Map origin in atlasinfo.txt and where a new SHINSOO character spawns (as Tests/E2E/TestServer.cs)</summary>
    private const int MapX = 409600, MapY = 896000, StartX = 475000, StartY = 966100;

    /// <summary>Wild Dog (level 1, 126 HP) of the mob_proto seed, and Sword+0 of the item_proto seed</summary>
    internal const uint WildDog = 101, Sword = 10;

    /// <summary>Gold a bot has when it clicks the shop</summary>
    private const uint ShopGold = 1_000_000;

    /// <summary>Seconds a dead dog takes to come back (regen.txt)</summary>
    private const int RespawnSeconds = 10;

    /// <summary>The shop of the last server started, which the process-wide click event opens</summary>
    private static Shop? _shop;

    private static int _shopRegistered;

    internal sealed record Running(IHost Host, string DataDir, ushort AuthPort, ushort GamePort);

    public static async Task<int> RunAsync(Options o)
    {
        using var logs = new ServerLog();
        var server = await StartAsync(o, logs);
        var host = server.Host;
        using var metrics = new TickMetrics();
        // the startup warnings (no animations, no quests: client data is not in the repo) are the same on every run
        logs.Clear();
        metrics.Mark("rampa");
        Console.WriteLine($"READY {server.AuthPort} {server.GamePort}");

        while (await Console.In.ReadLineAsync() is { } line && line != "STOP")
        {
            if (line == "MARK") metrics.Mark("regime");
        }

        var game = host.Services.GetRequiredService<IGameServer>();
        var result = new ServerResult(metrics.Windows(), game.Connections.Length,
            game.Connections.Count(c => c.Player is not null),
            Process.GetCurrentProcess().PeakWorkingSet64 / 1048576.0, logs.Warnings, logs.Errors, logs.SlowTicks,
            logs.Entries());
        Console.WriteLine("RESULT " + JsonSerializer.Serialize(result));
        await StopAsync(server);
        return 0;
    }

    /// <summary>
    /// Builds and starts the server; returns once both ports accept connections (<see cref="IServerBase.Listening"/>,
    /// not a log line: its text changed once and the wait timed out on every run)
    /// </summary>
    internal static async Task<Running> StartAsync(Options o, ILoggerProvider? logs = null)
    {
        var dataDir = Directory.CreateTempSubdirectory("qc-loadtest-").FullName;
        // one map that covers the SHINSOO start position, as in Tests/E2E/TestServer.cs, and the seed protos
        await File.WriteAllTextAsync(Path.Combine(dataDir, "atlasinfo.txt"), $"{MapName} {MapX} {MapY} 4 5\n");
        foreach (var proto in new[] { "item_proto", "mob_proto" })
        {
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Seed", proto), Path.Combine(dataDir, proto));
        }

        await WriteMonstersAsync(dataDir, o.MonsterCount);
        var authPort = o.AuthPort == 0 ? FreePort() : o.AuthPort;
        var gamePort = o.GamePort == 0 ? FreePort() : o.GamePort;

        var builder = SingleHost.CreateBuilder(["--environment=Development", "--Serilog:MinimumLevel:Default=Fatal"]);
        builder.Environment.ContentRootPath = dataDir;
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["maps:0"] = MapName });
        // every bot is on 127.0.0.1: no per-IP limits (S1-84, S2-09)
        builder.Services.Configure<HostingOptions>(HostingOptions.MODE_GAME, opts =>
        {
            opts.Port = gamePort;
            opts.MaxConnectionsPerIp = 0;
            opts.MaxLoginFailuresPerIp = 10_000; // counted, never reached
        });
        builder.Services.Configure<HostingOptions>(HostingOptions.MODE_AUTH, opts =>
        {
            opts.Port = authPort;
            opts.MaxConnectionsPerIp = 0;
            opts.MaxLoginFailuresPerIp = 10_000; // counted, never reached
        });
        if (logs is not null) builder.Logging.AddProvider(logs);
        var host = builder.Build();
        await SingleHost.MigrateAsync(host.Services);
        await Parallel.ForEachAsync(Enumerable.Range(0, o.Bots), async (i, _) =>
        {
            using var scope = host.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IAccountManager>()
                .CreateAsync(o.Prefix + i, o.Password, $"{o.Prefix}{i}@loadtest.test", "1234567");
        });

        await host.StartAsync();
        await Task.WhenAll(host.Services.GetServices<IHostedService>().OfType<IServerBase>().Select(s => s.Listening))
            .WaitAsync(TimeSpan.FromMinutes(1));

        // Every dog keeps the same shop (the seed has no NPC): Sword+0 at its proto price (the protos are loaded by
        // now). A bot does not pick up the gold of its kills, so the click tops its gold up (the click runs on the
        // tick): a purchase goes all the way to the inventory and the database. The click event is process-wide and
        // only piles up (a second one turns the click into a choice, with no shop): registered once per process, it
        // opens the shop of the last server started (the tests start several, one after the other).
        var shop = new Shop(host.Services.GetRequiredService<IItemManager>(),
            host.Services.GetRequiredService<ILogger<Shop>>());
        shop.AddItem(Sword, 1, 0);
        _shop = shop;
        if (Interlocked.Exchange(ref _shopRegistered, 1) == 0)
        {
            GameEventManager.RegisterNpcClickEvent("LoadTest shop", WildDog, (player, vid) =>
            {
                if (player.GetPoint(EPoint.GOLD) < ShopGold) player.SetPoint(EPoint.GOLD, ShopGold);
                _shop!.Open(player, vid);
                return Task.CompletedTask;
            });
        }
        return new Running(host, dataDir, authPort, gamePort);
    }

    internal static async Task StopAsync(Running server)
    {
        using (var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
        {
            await server.Host.StopAsync(stop.Token);
        }

        server.Host.Dispose();
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(server.DataDir, true);
        }
        catch (IOException)
        {
            // best effort
        }
    }

    /// <summary>
    /// maps/&lt;map&gt;/regen.txt: one wild dog per line within 1000 of the start (plus the map's own 500), respawned
    /// by the map <see cref="RespawnSeconds"/> after it dies. Coordinates in 100s of units from the map origin.
    /// </summary>
    private static async Task WriteMonstersAsync(string dataDir, int count)
    {
        var folder = Directory.CreateDirectory(Path.Combine(dataDir, "maps", MapName)).FullName;
        var line = $"m\t{(StartX - MapX) / 100}\t{(StartY - MapY) / 100}\t10\t10\t0\t0\t{RespawnSeconds}s\t100\t1\t{WildDog}\n";
        await File.WriteAllTextAsync(Path.Combine(folder, "regen.txt"), string.Concat(Enumerable.Repeat(line, count)));
    }

    private static ushort FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return (ushort)((IPEndPoint)listener.LocalEndpoint).Port;
    }

    /// <summary>
    /// TickDuration of every tick, and the time between two of them (the real tick period, also published by
    /// GameServer as TickPeriod). Cut into windows by Mark.
    /// </summary>
    private sealed class TickMetrics : IDisposable
    {
        private readonly MeterListener _listener = new();
        private readonly List<double> _duration = new(1 << 20);
        private readonly List<double> _interval = new(1 << 20);
        private readonly List<(string Name, int Duration, int Interval, Snapshot At)> _marks = [];
        private long _last;

        public TickMetrics()
        {
            _listener.InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter == GameServer.Meter && instrument.Name == "TickDuration")
                    listener.EnableMeasurementEvents(instrument);
            };
            // called on the tick thread; the lock is for Mark and Windows
            _listener.SetMeasurementEventCallback<double>((_, value, _, _) =>
            {
                var now = Stopwatch.GetTimestamp();
                lock (_duration)
                {
                    _duration.Add(value);
                    if (_last != 0) _interval.Add(Stopwatch.GetElapsedTime(_last, now).TotalMilliseconds);
                    _last = now;
                }
            });
            _listener.Start();
        }

        public void Mark(string name)
        {
            lock (_duration)
                _marks.Add((name, _duration.Count, _interval.Count, Snapshot.Take()));
        }

        public ServerWindow[] Windows()
        {
            Mark("fim");
            var windows = new ServerWindow[_marks.Count - 1];
            for (var i = 0; i < windows.Length; i++)
            {
                var (name, d0, i0, a) = _marks[i];
                var (_, d1, i1, b) = _marks[i + 1];
                double[] duration, interval;
                lock (_duration)
                {
                    duration = _duration[d0..d1].ToArray();
                    interval = _interval[i0..i1].ToArray();
                }
                var seconds = (b.Time - a.Time).TotalSeconds;
                windows[i] = new ServerWindow(name, seconds, Percentiles.Of(duration), Percentiles.Of(interval),
                    interval.Count(x => x > 50), (b.Cpu - a.Cpu).TotalSeconds / seconds * 100,
                    b.Gen0 - a.Gen0, b.Gen1 - a.Gen1, b.Gen2 - a.Gen2, (b.Pause - a.Pause).TotalMilliseconds,
                    (b.Allocated - a.Allocated) / 1048576.0 / seconds);
            }

            return windows;
        }

        public void Dispose() => _listener.Dispose();

        private readonly record struct Snapshot(TimeSpan Time, TimeSpan Cpu, int Gen0, int Gen1, int Gen2,
            TimeSpan Pause, long Allocated)
        {
            private static readonly Stopwatch Clock = Stopwatch.StartNew();

            public static Snapshot Take() => new(Clock.Elapsed, Process.GetCurrentProcess().TotalProcessorTime,
                GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2), GC.GetTotalPauseDuration(),
                GC.GetTotalAllocatedBytes());
        }
    }

    /// <summary>Counts the server's warnings and errors, grouped, with the first stack of each group</summary>
    private sealed class ServerLog : ILoggerProvider
    {
        private readonly ConcurrentDictionary<string, (int Count, string? Sample)> _entries = new();
        private int _warnings, _errors, _slowTicks;

        public int Warnings => _warnings;
        public int Errors => _errors;
        public int SlowTicks => _slowTicks;

        // errors first; the warnings of a player load ("Point X is not implemented") are many and always the same
        public ServerLogEntry[] Entries() => _entries
            .OrderByDescending(e => e.Key.StartsWith("Error", StringComparison.Ordinal) ||
                                    e.Key.StartsWith("Critical", StringComparison.Ordinal))
            .ThenByDescending(e => e.Value.Count).Take(12)
            .Select(e => new ServerLogEntry(e.Key, e.Value.Count, e.Value.Sample)).ToArray();

        public void Clear()
        {
            _entries.Clear();
            _warnings = _errors = _slowTicks = 0;
        }

        public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

        public void Dispose()
        {
        }

        private sealed class Logger(ServerLog log, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                if (!IsEnabled(logLevel)) return;
                var message = formatter(state, exception);
                Interlocked.Increment(ref logLevel == LogLevel.Warning ? ref log._warnings : ref log._errors);
                if (message.StartsWith("Server is running slow", StringComparison.Ordinal))
                    Interlocked.Increment(ref log._slowTicks);
                var key = LoadTest.Errors.Key($"{logLevel} {category}: {message}" +
                                     (exception is null ? "" : $" [{exception.GetType().Name}: {exception.Message}]"));
                log._entries.AddOrUpdate(key, (1, exception?.ToString()), (_, e) => (e.Count + 1, e.Sample));
            }
        }
    }
}
