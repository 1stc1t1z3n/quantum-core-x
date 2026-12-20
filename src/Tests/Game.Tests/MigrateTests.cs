using Core.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NSubstitute;
using QuantumCore;
using QuantumCore.Game.Persistence;
using QuantumCore.Game.Persistence.Entities;
using QuantumCore.Game.Persistence.Extensions;
using QuantumCore.Tests;
using Serilog;
using Testcontainers.MySql;
using Testcontainers.PostgreSql;

namespace Game.Tests;

public class MigrateTests(ProviderDatabases databases)
{
    [Fact]
    public async Task MysqlAsync()
    {
        var container = new MySqlBuilder("mysql:9.7.2")
            .WithDatabase("game")
            .WithUsername("metin2")
            .WithPassword("metin2")
            .Build();
        await container.StartAsync(TestContext.Current.CancellationToken);
        await ExecuteMigrateAsync(DatabaseProvider.MYSQL, container.GetConnectionString());
        Assert.True(true);
    }

    [Fact]
    public async Task PostgresqlAsync()
    {
        var container = new PostgreSqlBuilder("postgres:18.4-alpine3.24")
            .WithDatabase("game")
            .WithUsername("metin2")
            .WithPassword("metin2")
            .Build();
        await container.StartAsync(TestContext.Current.CancellationToken);
        await ExecuteMigrateAsync(DatabaseProvider.POSTGRESQL, container.GetConnectionString());
        Assert.True(true);
    }

    [Fact]
    public async Task SqliteAsync()
    {
        var fileName = $"{Guid.NewGuid()}.testdb";
        await ExecuteMigrateAsync(DatabaseProvider.SQLITE, $"Data Source={fileName};");
        Assert.True(true);
    }

    [Theory]
    [InlineData(DatabaseProvider.SQLITE, "Production", 1)]
    [InlineData(DatabaseProvider.SQLITE, "Development", 0)]
    [InlineData(DatabaseProvider.MYSQL, "Production", 1)]
    [InlineData(DatabaseProvider.MYSQL, "Development", 0)]
    [InlineData(DatabaseProvider.POSTGRESQL, "Production", 1)]
    [InlineData(DatabaseProvider.POSTGRESQL, "Development", 0)]
    public async Task RevokeSeedOperatorOutsideDevelopmentAsync(DatabaseProvider provider, string environment,
        int removed)
    {
        var hostEnvironment = Substitute.For<IHostEnvironment>();
        hostEnvironment.EnvironmentName.Returns(environment);
        await using var services = BuildServices(provider, await databases.NewDatabaseAsync(provider),
            hostEnvironment);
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