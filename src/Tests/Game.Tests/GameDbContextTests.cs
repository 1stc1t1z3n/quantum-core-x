using System.Collections.Concurrent;
using System.Data.Common;
using AwesomeAssertions;
using Core.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NSubstitute;
using QuantumCore;
using QuantumCore.API;
using QuantumCore.Game.Persistence;
using QuantumCore.Game.Persistence.Extensions;
using QuantumCore.Tests;

namespace Game.Tests;

/// <summary>
/// Every provider's <see cref="GameDbContext"/> goes through the base OnConfiguring: the logger from DI (PostgreSQL
/// and SQLite had none) and the interceptors from DI, once each
/// </summary>
public class GameDbContextTests(TestDatabases databases)
{
    [Theory]
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task Query_GoesToTheLoggerAndThroughTheInterceptorOnceAsync(DatabaseProvider provider)
    {
        var connectionString = await databases.CreateAsync(provider);
        using var logs = new Logs();
        var interceptor = new CountingInterceptor();
        await using var services = new ServiceCollection()
            .AddLogging(x => x.ClearProviders().AddProvider(logs).SetMinimumLevel(LogLevel.Information))
            .AddSingleton(Substitute.For<IHostEnvironment>())
            .AddSingleton<IConfiguration>(_ => new ConfigurationBuilder().Build())
            .AddGameDatabase()
            .Configure<DatabaseOptions>(HostingOptions.MODE_GAME, opts =>
            {
                opts.ConnectionString = connectionString;
                opts.Provider = provider;
            })
            .AddSingleton<IInterceptor>(interceptor)
            .BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GameDbContext>();
        await db.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
        logs.Messages.Clear();
        interceptor.Readers = 0;

        await db.Players.CountAsync(TestContext.Current.CancellationToken);

        interceptor.Readers.Should().Be(1, "the interceptors are added once");
        logs.Messages.Should().Contain(x => x.Contains("Players", StringComparison.Ordinal),
            "{0} logs its commands to the logger from DI", provider);
        await db.Database.EnsureDeletedAsync(TestContext.Current.CancellationToken);
    }

    private sealed class CountingInterceptor : DbCommandInterceptor
    {
        public int Readers;

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Readers);
            return ValueTask.FromResult(result);
        }
    }

    private sealed class Logs : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> Messages { get; } = new();

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            ArgumentNullException.ThrowIfNull(formatter);
            Messages.Enqueue(formatter(state, exception));
        }

        public void Dispose()
        {
        }
    }
}
