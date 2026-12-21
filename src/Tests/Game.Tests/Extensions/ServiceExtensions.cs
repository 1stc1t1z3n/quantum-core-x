using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using QuantumCore.API;
using QuantumCore.Caching;
using QuantumCore.Caching.InMemory;
using QuantumCore.Game.Persistence;
using Serilog;
using Serilog.Events;

namespace Game.Tests.Extensions;

public static class ServiceExtensions
{
    /// <summary>
    /// The two cache stores in memory, as Single does: the real ones connect to a Redis that is not there and block
    /// the first <see cref="ICacheManager"/> for the connect timeout (~4 s per test class instance)
    /// </summary>
    public static IServiceCollection UseInMemoryCache(this IServiceCollection services)
    {
        services.Replace(new ServiceDescriptor(typeof(IRedisStore), CacheStoreType.SHARED, typeof(InMemoryRedisStore),
            ServiceLifetime.Singleton));
        return services.Replace(new ServiceDescriptor(typeof(IRedisStore), CacheStoreType.SERVER,
            typeof(InMemoryRedisStore), ServiceLifetime.Singleton));
    }

    public static IServiceCollection AddQuantumCoreTestLogger(this IServiceCollection services)
    {
        services.AddLogging(logging =>
        {
            logging.ClearProviders();
            logging.AddSerilog(new LoggerConfiguration()
                .WriteTo.Console()
                .MinimumLevel.Override("Microsoft.EntityFrameworkCore.Query", LogEventLevel.Warning)
                .CreateLogger());
        });
        return services;
    }

    /// <summary>How long <see cref="DisposeDrainedAsync"/> waits for the write-behind to drain</summary>
    public static readonly TimeSpan DrainTimeout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Drains the write-behind, then disposes the services. Disposing alone stops the write-behind without
    /// waiting for its consumer (as if the process died), so a batch still being written keeps the SQLite file
    /// open and the next test of a fixture with a fixed file name cannot delete it. A write-behind that does not
    /// drain within <paramref name="timeout"/> (<see cref="DrainTimeout"/>) is killed, with its LogCritical, and
    /// fails the test instead of hanging it.
    /// </summary>
    public static async ValueTask DisposeDrainedAsync(this ServiceProvider services, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var drained = true;
        if (services.GetService<WriteBehindQueue>() is { } writeBehind)
        {
            using var cts = new CancellationTokenSource(timeout ?? DrainTimeout);
            await writeBehind.StopAsync(cts.Token);
            drained = !cts.IsCancellationRequested;
        }

        await services.DisposeAsync();
        if (!drained)
        {
            throw new TimeoutException(
                $"The write-behind did not drain within {(timeout ?? DrainTimeout).TotalSeconds:0.#} s");
        }
    }
}