using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using QuantumCore;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.API.Packets;
using QuantumCore.API.Packets.Skills;
using QuantumCore.Auth.Persistence;
using QuantumCore.Game;
using QuantumCore.HeadlessClient;
using QuantumCore.Single;
using Xunit;

namespace E2E;

/// <summary>
/// The <c>Single</c> server (auth + game) in this process, with its own SQLite database in a temp folder,
/// in-memory cache and free ports, so test classes run in parallel without Docker.
/// Use it as a class fixture (one server per test class) or create one inside a test.
/// </summary>
/// <remarks>
/// The migration seed already has the account <c>admin</c> with the character <c>Admin</c> as PID 1, which is
/// the only player in the <c>Operator</c> group (<c>PermUser</c>). Characters the bots create start at PID 2.
/// The server runs in <c>Development</c>: outside it the seeded Operator grant of PID 1 is removed at startup.
/// </remarks>
public sealed class TestServer : IAsyncLifetime
{
    public const string Password = "e2e-password";

    /// <summary>Map hosted by the test server; it covers the SHINSOO start position (475000, 966100)</summary>
    public const string MapName = "metin2_map_a1";

    public static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(10);

    // ponytail: workaround, not a fix. Loading a player registers quest events in the static, non-thread-safe
    // GameEventManager (TestQuest.Init), shared by every server in this process; two loads at once corrupt it.
    // Remove with the fix and un-skip ConcurrentLoginTests.
    internal static readonly SemaphoreSlim CharacterLoadLock = new(1, 1);

    private readonly string _dataDir = Directory.CreateTempSubdirectory("qc-e2e-").FullName;
    private readonly CapturingLoggerProvider _logs = new();
    private IHost? _host;

    public IServiceProvider Services => _host?.Services ?? throw new InvalidOperationException("Not started");
    public IPEndPoint Auth { get; private set; } = null!;
    public IPEndPoint Game { get; private set; } = null!;

    /// <summary>Time from building the host until the game server accepts logins</summary>
    public TimeSpan StartupTime { get; private set; }

    /// <summary>Everything the server logged at Information or above, as "Level Category: message"</summary>
    public IReadOnlyCollection<string> Logs => _logs.Messages;

    public async ValueTask InitializeAsync()
    {
        var stopwatch = Stopwatch.StartNew();
        var (authPort, gamePort) = GetFreePorts();
        Auth = new IPEndPoint(IPAddress.Loopback, authPort);
        Game = new IPEndPoint(IPAddress.Loopback, gamePort);

        // Minimal seed: one local map where new SHINSOO characters (the default empire of a new account) spawn.
        // Without atlasinfo.txt the default atlas places this map elsewhere and the player never joins the world.
        // No client data (protos, map files) is needed.
        await File.WriteAllTextAsync(Path.Combine(_dataDir, "atlasinfo.txt"), $"{MapName} 409600 896000 4 5\n");

        // console/file logs only from Error up (the player load logs hundreds of warnings); Logs keeps Information
        var builder = SingleHost.CreateBuilder(["--environment=Development", "--Serilog:MinimumLevel:Default=Error"]);
        // database.db and the game data are read through the content root
        builder.Environment.ContentRootPath = _dataDir;
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["maps:0"] = MapName });
        builder.Services.Configure<HostingOptions>(HostingOptions.MODE_GAME, opts => opts.Port = gamePort);
        builder.Services.Configure<HostingOptions>(HostingOptions.MODE_AUTH, opts => opts.Port = authPort);
        builder.Logging.AddProvider(_logs);
        _host = builder.Build();

        using var cts = new CancellationTokenSource(StartTimeout);
        await SingleHost.MigrateAsync(_host.Services);
        await _host.StartAsync(cts.Token);
        // The game port accepts sockets before the world is loaded, but only puts connections into the
        // login phase from this log line on (GameServer.ExecuteAsync).
        await _logs.WaitForGameListeningAsync(cts.Token);
        StartupTime = stopwatch.Elapsed;
    }

    /// <summary>Creates an auth account with <see cref="Password"/></summary>
    public async Task CreateAccountAsync(string username)
    {
        using var scope = Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IAccountManager>()
            .CreateAsync(username, Password, $"{username}@e2e.test", "1234567");
    }

    /// <summary>
    /// New account, login, new character, enter the game. Returns once the player is in the world: the server
    /// sends <see cref="SkillLevels"/> after <c>IWorld.SpawnEntity</c> (<c>EnterGameHandler</c>), whereas
    /// <c>GcPhase(GAME)</c> comes before it.
    /// </summary>
    public async Task<(HeadlessClient Bot, Character Character)> EnterNewCharacterAsync(string username,
        string characterName, CancellationToken cancellationToken)
    {
        await CreateAccountAsync(username);
        var bot = await HeadlessClient.ConnectAsync(Auth, Game, username, Password,
            cancellationToken: cancellationToken);
        try
        {
            Character character;
            await CharacterLoadLock.WaitAsync(cancellationToken);
            try
            {
                character = await bot.CreateOrSelectCharacterAsync(characterName, EPlayerClassGendered.SURA_MALE,
                    cancellationToken);
                // GcPhase(GAME) means the SelectCharacter handler (player load) has finished
                await bot.EnterGameAsync(cancellationToken);
            }
            finally
            {
                CharacterLoadLock.Release();
            }

            await bot.WaitForAsync<SkillLevels>(null, HeadlessClient.DefaultTimeout, cancellationToken);
            return (bot, character);
        }
        catch
        {
            await bot.DisposeAsync();
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            using var cts = new CancellationTokenSource(StopTimeout);
            try
            {
                await _host.StopAsync(cts.Token);
            }
            finally
            {
                _host.Dispose();
            }
        }

        _logs.Dispose();

        // pooled SQLite connections keep database.db open on Windows
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_dataDir, true);
        }
        catch (IOException)
        {
            // best effort: a leftover temp folder is not worth failing the run
        }
    }

    // ponytail: a port can in theory be taken between releasing it here and the server binding it;
    // Port = 0 needs ServerBase to expose the bound endpoint.
    private static (ushort Auth, ushort Game) GetFreePorts()
    {
        using var auth = new TcpListener(IPAddress.Loopback, 0);
        using var game = new TcpListener(IPAddress.Loopback, 0);
        auth.Start();
        game.Start();
        return ((ushort)((IPEndPoint)auth.LocalEndpoint).Port, (ushort)((IPEndPoint)game.LocalEndpoint).Port);
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        private readonly ConcurrentQueue<string> _messages = new();
        private readonly TaskCompletionSource _gameListening =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IReadOnlyCollection<string> Messages => _messages;
        public Task WaitForGameListeningAsync(CancellationToken cancellationToken) =>
            _gameListening.Task.WaitAsync(cancellationToken);

        public ILogger CreateLogger(string categoryName) => new CapturingLogger(this, categoryName);

        public void Dispose()
        {
        }

        private sealed class CapturingLogger(CapturingLoggerProvider provider, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                if (!IsEnabled(logLevel)) return;
                var message = formatter(state, exception);
                provider._messages.Enqueue($"{logLevel} {category}: {message}");
                if (category == typeof(GameServer).FullName && message == "Start listening for connections...")
                {
                    provider._gameListening.TrySetResult();
                }
            }
        }
    }
}
