#pragma warning disable xUnit1051 // short calls on a local database
using AwesomeAssertions;
using Core.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using QuantumCore;
using QuantumCore.Game.Persistence;
using QuantumCore.Game.Persistence.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Game.Tests;

/// <summary>S2-49: the log of the GM commands, in the game's database, written outside the tick</summary>
public sealed class GmCommandLogTests : IAsyncLifetime
{
    private readonly string _file = $"{Guid.NewGuid()}.testdb";
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2030, 6, 1, 12, 0, 0, TimeSpan.Zero));
    private readonly List<ServiceProvider> _providers = [];

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        foreach (var provider in _providers) await provider.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        File.Delete(_file);
    }

    private async Task<ServiceProvider> BuildAsync(string file, int retentionDays = 0, bool migrate = true)
    {
        var provider = new ServiceCollection().AddLogging()
            .AddSingleton(Substitute.For<IHostEnvironment>())
            .AddSingleton<IConfiguration>(_ => new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["GmCommandLog:RetentionDays"] = retentionDays.ToString() })
                .Build())
            .AddSingleton<TimeProvider>(_time)
            .AddGameDatabase()
            .Configure<DatabaseOptions>(HostingOptions.MODE_GAME, o =>
            {
                o.ConnectionString = $"Data Source={file};";
                o.Provider = DatabaseProvider.SQLITE;
            })
            .BuildServiceProvider();
        _providers.Add(provider);
        if (migrate) await provider.GetRequiredService<GameDbContext>().Database.MigrateAsync();
        return provider;
    }

    private static GmCommandRecord Line(DateTime at, string command = "kick") => new(at, Guid.NewGuid(), 7, "Mestre", command,
        "Fulano", "Fulano", GmCommandResult.EXECUTED, null);

    [Fact]
    public async Task TheLog_WritesWhatWasRecorded_InTheGameDatabaseAsync()
    {
        var provider = await BuildAsync(_file);
        var log = provider.GetRequiredService<GmCommandLog>();
        await log.StartAsync(default);
        log.Record(Line(_time.GetUtcNow().UtcDateTime));
        await log.DrainAsync();

        (await provider.GetRequiredService<GameDbContext>().GmCommandLog.SingleAsync()).Command.Should().Be("kick");
    }

    [Fact]
    public async Task ADatabaseThatRefuses_StopsNothing_AndTheLinesAreCountedAsLostAsync()
    {
        var provider = await BuildAsync($"{Guid.NewGuid()}.testdb", migrate: false); // no table
        var log = provider.GetRequiredService<GmCommandLog>();
        log.RetryDelay = TimeSpan.Zero;
        await log.StartAsync(default);

        log.Record(Line(_time.GetUtcNow().UtcDateTime));
        await log.DrainAsync();

        log.Lost.Should().Be(1);
    }

    [Fact]
    public async Task Retention_IsOffByDefault_AndWhenOnRemovesOnlyTheOldLinesAsync()
    {
        var kept = await BuildAsync(_file);
        var now = _time.GetUtcNow().UtcDateTime;
        var db = kept.GetRequiredService<GameDbContext>();
        var log = kept.GetRequiredService<GmCommandLog>();
        await log.StartAsync(default);
        log.Record(Line(now.AddDays(-400), "old"));
        log.Record(Line(now.AddHours(-1), "new"));
        await log.DrainAsync();

        (await log.PurgeAsync()).Should().Be(0, "retention 0: nothing is ever removed");
        (await db.GmCommandLog.CountAsync()).Should().Be(2);

        var purging = await BuildAsync(_file, retentionDays: 30);
        (await purging.GetRequiredService<GmCommandLog>().PurgeAsync()).Should().Be(1);
        (await db.GmCommandLog.AsNoTracking().Select(x => x.Command).ToListAsync()).Should().Equal("new");
    }
}
