using Core.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NSubstitute;
using QuantumCore;
using QuantumCore.Game.Persistence;
using Serilog;
using QuantumCore.Tests;

namespace Game.Tests.Fixtures;

/// <summary>A migrated MySQL database of its own, on the MySQL of <see cref="TestDatabases"/></summary>
public class DatabaseFixture(TestDatabases databases) : IAsyncLifetime
{
    public string ConnectionString { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        var connectionString = ConnectionString = await databases.CreateAsync(DatabaseProvider.MYSQL);
        var provider = new ServiceCollection()
            .AddLogging(x =>
            {
                x.ClearProviders();
                x.AddSerilog(new LoggerConfiguration()
                    .WriteTo.Console()
                    .CreateLogger());
            })
            .Configure<DatabaseOptions>(HostingOptions.MODE_GAME, opts =>
            {
                opts.ConnectionString = connectionString;
                opts.Provider = DatabaseProvider.MYSQL;
            })
            .AddDbContext<MySqlGameDbContext>(cfg =>
            {
                cfg.UseMySql(connectionString, ServerVersion.AutoDetect(connectionString));
            })
            .AddSingleton(Substitute.For<IHostEnvironment>())
            .BuildServiceProvider();
        await using (var scope = provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MySqlGameDbContext>();
            await db.Database.MigrateAsync();
        }
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}