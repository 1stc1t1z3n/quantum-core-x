using Core.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using QuantumCore.API;
using QuantumCore.Auth;
using QuantumCore.Auth.Extensions;
using QuantumCore.Auth.Persistence;
using QuantumCore.Caching;
using QuantumCore.Caching.InMemory;
using QuantumCore.Game;
using QuantumCore.Game.Extensions;
using QuantumCore.Game.Persistence;

namespace QuantumCore.Single;

/// <summary>
/// Auth and game in one process, SQLite (<c>database.db</c> in the content root) and in-memory cache.
/// Used by <c>Program</c> and by the in-process server of <c>Tests/E2E</c>, which overrides the content
/// root and the ports before building.
/// </summary>
public static class SingleHost
{
    public const ushort GamePort = 13001;
    public const ushort AuthPort = 11002;

    public static HostApplicationBuilder CreateBuilder(string[] args)
    {
        var hostBuilder = QuantumCoreHost.CreateBuilder(args);
        hostBuilder.Configuration.AddQuantumCoreDefaults();
        hostBuilder.Services.AddGameServices();
        hostBuilder.Services.AddAuthServices();
        hostBuilder.Services.AddHostedService<GameServer>();
        hostBuilder.Services.AddHostedService<AuthServer>();
        hostBuilder.Services.AddSingleton<IGameServer>(provider =>
            provider.GetServices<IHostedService>().OfType<GameServer>().Single());
        hostBuilder.Services.AddSingleton<IServerBase>(provider =>
            provider.GetServices<IHostedService>().OfType<GameServer>().Single());

        // overrides
        // one process: the game asks the account service directly, with no HTTP and no credential
        hostBuilder.Services.RemoveAll<IDeleteCodeChecker>();
        hostBuilder.Services.AddScoped<IDeleteCodeChecker, DeleteCodeVerifier>();
        hostBuilder.Services.RemoveAll<ISanctionService>();
        hostBuilder.Services.AddScoped<ISanctionService, SanctionService>();
        hostBuilder.Services.RemoveAll<IAccountLanguageWriter>();
        hostBuilder.Services.AddScoped<IAccountLanguageWriter, AccountLanguageWriter>();
        hostBuilder.Services.Replace(new ServiceDescriptor(typeof(IRedisStore), CacheStoreType.SHARED,
            typeof(InMemoryRedisStore), ServiceLifetime.Singleton));
        hostBuilder.Services.Replace(new ServiceDescriptor(typeof(IRedisStore), CacheStoreType.SERVER,
            typeof(InMemoryRedisStore), ServiceLifetime.Singleton));
        hostBuilder.Services.AddSingleton<IConfigureOptions<DatabaseOptions>>(provider =>
        {
            var fileProvider = provider.GetRequiredService<IFileProvider>();
            var filePath = fileProvider.GetFileInfo("database.db").PhysicalPath;
            return new ConfigureNamedOptions<DatabaseOptions>(HostingOptions.MODE_GAME, opts =>
            {
                opts.Provider = DatabaseProvider.SQLITE;
                opts.ConnectionString = $"Data Source={filePath}";
            });
        });
        hostBuilder.Services.AddSingleton<IConfigureOptions<DatabaseOptions>>(provider =>
        {
            var fileProvider = provider.GetRequiredService<IFileProvider>();
            var filePath = fileProvider.GetFileInfo("database.db").PhysicalPath;
            return new ConfigureNamedOptions<DatabaseOptions>(HostingOptions.MODE_AUTH, opts =>
            {
                opts.Provider = DatabaseProvider.SQLITE;
                opts.ConnectionString = $"Data Source={filePath}";
            });
        });
        hostBuilder.Services.Configure<HostingOptions>(HostingOptions.MODE_GAME, opts => { opts.Port = GamePort; });
        hostBuilder.Services.Configure<HostingOptions>(HostingOptions.MODE_AUTH, opts => { opts.Port = AuthPort; });

        return hostBuilder;
    }

    /// <summary>Creates or updates the SQLite database of both servers</summary>
    public static async Task MigrateAsync(IServiceProvider services, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);
        using var serviceScope = services.CreateScope();
        var gameDb = serviceScope.ServiceProvider.GetRequiredService<GameDbContext>();
        var accountDb = serviceScope.ServiceProvider.GetRequiredService<AuthDbContext>();
        var logger = serviceScope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(SingleHost));
        await gameDb.LogNamesTheMigrationRenamesAsync(logger, cancellationToken);
        await gameDb.Database.MigrateAsync(cancellationToken);
        await gameDb.RevokeSeedOperatorOutsideDevelopmentAsync(cancellationToken);
        await accountDb.Database.MigrateAsync(cancellationToken);
        await accountDb.LockSeedAccountOutsideDevelopmentAsync(
            serviceScope.ServiceProvider.GetRequiredService<IHostEnvironment>(), cancellationToken);
    }
}
