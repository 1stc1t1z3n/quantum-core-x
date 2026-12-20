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
using QuantumCore.Auth.Persistence;
using QuantumCore.Game;
using QuantumCore.Single;

namespace QuantumCore.LoadTest;

/// <summary>
/// The Single server like the in-process server of Tests/E2E (Development, SQLite in a temp folder, in-memory
/// cache, one empty map), plus the accounts of the bots and the tick metrics of <see cref="GameServer.Meter"/>.
/// Prints "READY authPort gamePort", then reads MARK (start of a new window) and STOP from stdin and prints
/// "RESULT json".
/// </summary>
internal static class Serve
{
    private const string MapName = "metin2_map_a1";

    public static async Task<int> RunAsync(Options o)
    {
        var dataDir = Directory.CreateTempSubdirectory("qc-loadtest-").FullName;
        // one map that covers the SHINSOO start position, as in Tests/E2E/TestServer.cs; no client data needed
        await File.WriteAllTextAsync(Path.Combine(dataDir, "atlasinfo.txt"), $"{MapName} 409600 896000 4 5\n");
        var authPort = o.AuthPort == 0 ? FreePort() : o.AuthPort;
        var gamePort = o.GamePort == 0 ? FreePort() : o.GamePort;

        using var logs = new ServerLog();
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
        builder.Logging.AddProvider(logs);
        using var host = builder.Build();
        await SingleHost.MigrateAsync(host.Services);
        await Parallel.ForEachAsync(Enumerable.Range(0, o.Bots), async (i, _) =>
        {
            using var scope = host.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IAccountManager>()
                .CreateAsync(o.Prefix + i, o.Password, $"{o.Prefix}{i}@loadtest.test", "1234567");
        });

        using var metrics = new TickMetrics();
        await host.StartAsync();
        await logs.WaitForListeningAsync(TimeSpan.FromMinutes(1));
        // the startup warnings (no protos, no shops: client data is not in the repo) are the same on every run
        logs.Clear();
        metrics.Mark("rampa");
        Console.WriteLine($"READY {authPort} {gamePort}");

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

        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await host.StopAsync(stop.Token);
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(dataDir, true);
        }
        catch (IOException)
        {
            // best effort
        }

        return 0;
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
        private readonly TaskCompletionSource _listening = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ConcurrentDictionary<string, (int Count, string? Sample)> _entries = new();
        private int _warnings, _errors, _slowTicks;

#pragma warning disable VSTHRD003 // completed by this instance's logger
        public Task WaitForListeningAsync(TimeSpan timeout) => _listening.Task.WaitAsync(timeout);
#pragma warning restore VSTHRD003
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
            private readonly bool _gameServer = category == typeof(GameServer).FullName;

            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) =>
                logLevel >= LogLevel.Warning || (_gameServer && logLevel == LogLevel.Information);

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                if (!IsEnabled(logLevel)) return;
                var message = formatter(state, exception);
                if (logLevel == LogLevel.Information)
                {
                    if (message == "Start listening for connections...") log._listening.TrySetResult();
                    return;
                }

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
