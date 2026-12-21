using Core.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NSubstitute;
using QuantumCore;
using QuantumCore.Game.Persistence;
using QuantumCore.Game.Persistence.Entities;
using QuantumCore.Game.Persistence.Extensions;
using Serilog;
using QuantumCore.Tests;

namespace Game.Tests;

/// <param name="databases">MySQL and PostgreSQL databases on the containers of the test process</param>
public class MigrateTests(TestDatabases databases)
{
    [Fact]
    public async Task MysqlAsync()
    {
        await ExecuteMigrateAsync(DatabaseProvider.MYSQL, await databases.CreateAsync(DatabaseProvider.MYSQL));
        Assert.True(true);
    }

    [Fact]
    public async Task PostgresqlAsync()
    {
        await ExecuteMigrateAsync(DatabaseProvider.POSTGRESQL, await databases.CreateAsync(DatabaseProvider.POSTGRESQL));
        Assert.True(true);
    }

    [Fact]
    public async Task SqliteAsync()
    {
        var fileName = $"{Guid.NewGuid()}.testdb";
        await ExecuteMigrateAsync(DatabaseProvider.SQLITE, $"Data Source={fileName};");
        Assert.True(true);
    }

    /// <summary>
    /// F2-01: adding the socket and bonus columns keeps the items there were (with no bonuses), and going back
    /// down and up again keeps them too.
    /// </summary>
    [Fact]
    public async Task SqliteItemSocketsAndBonuses_UpAndDown_KeepsTheItemsAsync()
    {
        const string before = "20261220000316_AddPlayerRandomHpSp";
        var ct = TestContext.Current.CancellationToken;
        await using var services = BuildServices(DatabaseProvider.SQLITE, $"Data Source={Guid.NewGuid()}.testdb;");
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GameDbContext>();
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(before, ct);
        var id = Guid.NewGuid();
        var text = id.ToString().ToUpperInvariant(); // how EF keeps a Guid in SQLite
        await db.Database.ExecuteSqlAsync(
            $"INSERT INTO Items (Id, PlayerId, ItemId, Window, Position, Count) VALUES ({text}, 1, 10, 1, 3, 1)", ct);

        await migrator.MigrateAsync(null, ct);
        var item = await db.Items.AsNoTracking().Where(x => x.Id == id).SelectInstance().SingleAsync(ct);
        Assert.Equal((10u, 3u, (byte)1), (item.ItemId, item.Position, item.Count));
        Assert.Equal([0, 0, 0], item.Sockets);
        Assert.All(item.Attributes, x => Assert.Equal(default, x));
        await db.Items.Where(x => x.Id == id).ExecuteUpdateAsync(x => x.SetProperty(i => i.AttrType0, (byte)1), ct);

        await migrator.MigrateAsync(before, ct);
        await migrator.MigrateAsync(null, ct);
        Assert.Equal(10u, await db.Items.Where(x => x.Id == id).Select(x => x.ItemId).SingleAsync(ct));
    }

    /// <summary>
    /// The session number column joins a database with characters: they keep their data and start at 0 (a character
    /// never selected, whose writes carry 0), and the migration goes down and up again. Rollback plan: the Down of
    /// the migration drops the column; no application code of an older version reads it.
    /// </summary>
    [Theory]
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task SessionNumber_JoinsExistingCharacters_UpAndDown_KeepsThemAsync(DatabaseProvider provider)
    {
        var before = provider switch
        {
            DatabaseProvider.SQLITE => "20261220160000_AddGrandMasterReads",
            DatabaseProvider.MYSQL => "20261220160002_AddGrandMasterReads",
            _ => "20261220160004_AddGrandMasterReads",
        };
        var ct = TestContext.Current.CancellationToken;
        await using var services = BuildServices(provider, await databases.CreateAsync(provider));
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GameDbContext>();
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(before, ct);
        // the seeded character, with data of a played one (the column does not exist yet: only Gold is touched)
        await db.Players.Where(x => x.Id == 1).ExecuteUpdateAsync(x => x.SetProperty(p => p.Gold, 12345u), ct);

        await migrator.MigrateAsync(null, ct);
        var row = await db.Players.AsNoTracking().Where(x => x.Id == 1).Select(x => new { x.Gold, x.SessionNumber })
            .SingleAsync(ct);
        Assert.Equal((12345u, 0L), (row.Gold, row.SessionNumber));
        await db.Players.Where(x => x.Id == 1).ExecuteUpdateAsync(x => x.SetProperty(p => p.SessionNumber, 7L), ct);

        await migrator.MigrateAsync(before, ct);
        Assert.Equal(12345u, await db.Players.Where(x => x.Id == 1).Select(x => x.Gold).SingleAsync(ct));
        await migrator.MigrateAsync(null, ct);
        row = await db.Players.AsNoTracking().Where(x => x.Id == 1).Select(x => new { x.Gold, x.SessionNumber })
            .SingleAsync(ct);
        Assert.Equal((12345u, 0L), (row.Gold, row.SessionNumber));
    }

    /// <summary>
    /// The GM command log table joins a database with data: nothing else changes, and the migration goes down and up
    /// again. Rollback plan: the Down drops the table (the log is lost, nothing else reads it).
    /// </summary>
    [Theory]
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task GmCommandLog_UpAndDown_KeepsTheRestAsync(DatabaseProvider provider)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var services = BuildServices(provider, await databases.CreateAsync(provider));
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GameDbContext>();
        var migrations = db.Database.GetMigrations().ToList();
        var before = migrations[migrations.FindIndex(x => x.EndsWith("_AddGmCommandLog", StringComparison.Ordinal)) - 1];
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(before, ct);
        await db.Players.Where(x => x.Id == 1).ExecuteUpdateAsync(x => x.SetProperty(p => p.Gold, 4321u), ct);

        await migrator.MigrateAsync(null, ct);
        Assert.Equal(0, await db.GmCommandLog.CountAsync(ct));
        db.GmCommandLog.Add(new GmCommandLogEntry
        {
            OccurredAt = DateTime.UtcNow, AccountId = Guid.NewGuid(), PlayerId = 1, PlayerName = "Admin",
            Command = "kick", Arguments = "x", Result = GmCommandResult.EXECUTED,
        });
        await db.SaveChangesAsync(ct);
        Assert.Equal(1, await db.GmCommandLog.CountAsync(ct));

        await migrator.MigrateAsync(before, ct);
        Assert.Equal(4321u, await db.Players.Where(x => x.Id == 1).Select(x => x.Gold).SingleAsync(ct));
        await migrator.MigrateAsync(null, ct);
        Assert.Equal(0, await db.GmCommandLog.CountAsync(ct));
    }

    [Theory]
    [InlineData("Production", 1)]
    [InlineData("Development", 0)]
    public async Task RevokeSeedOperatorOutsideDevelopmentAsync(string environment, int removed)
    {
        var fileName = $"{Guid.NewGuid()}.testdb";
        var hostEnvironment = Substitute.For<IHostEnvironment>();
        hostEnvironment.EnvironmentName.Returns(environment);
        await using var services = BuildServices(DatabaseProvider.SQLITE, $"Data Source={fileName};", hostEnvironment);
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GameDbContext>();
        await db.Database.MigrateAsync(TestContext.Current.CancellationToken);
        var seedGrant = db.PermissionUsers.Where(x =>
            x.PlayerId == PermUser.SeedOperatorPlayerId && x.GroupId == PermGroup.OperatorGroup);
        Assert.Equal(1, await seedGrant.CountAsync(TestContext.Current.CancellationToken));

        var ct = TestContext.Current.CancellationToken;
        Assert.Equal(removed, await db.RevokeSeedOperatorOutsideDevelopmentAsync(ct));
        Assert.Equal(1 - removed, await seedGrant.CountAsync(ct));
        Assert.Equal(0, await db.RevokeSeedOperatorOutsideDevelopmentAsync(ct)); // idempotent
    }

    private static async Task ExecuteMigrateAsync(DatabaseProvider provider, string connectionString)
    {
        await using var services = BuildServices(provider, connectionString);
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GameDbContext>();
        await db.Database.MigrateAsync();
    }

    private static ServiceProvider BuildServices(DatabaseProvider provider, string connectionString,
        IHostEnvironment? hostEnvironment = null)
    {
        return new ServiceCollection()
            .AddLogging(cfg =>
            {
                cfg.ClearProviders();
                cfg.AddSerilog(new LoggerConfiguration()
                    .WriteTo.Console()
                    .WriteTo.Console()
                    .MinimumLevel.Debug()
                    .CreateLogger());
            })
            .AddSingleton(hostEnvironment ?? Substitute.For<IHostEnvironment>())
            .AddSingleton<IConfiguration>(_ => new ConfigurationBuilder().Build())
            .AddGameDatabase()
            .Configure<DatabaseOptions>(HostingOptions.MODE_GAME, opts =>
            {
                opts.ConnectionString = connectionString;
                opts.Provider = provider;
            })
            .BuildServiceProvider();
    }
}