using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using QuantumCore.API;
using StackExchange.Redis;

namespace QuantumCore.Caching.Extensions;

public static class ServiceExtensions
{
    public static IServiceCollection AddQuantumCoreCaching(this IServiceCollection services)
    {
        services.AddOptions<CacheOptions>()
            .BindConfiguration("Cache")
            .ValidateDataAnnotations();
        // one per process, connected when the first Redis store is built (Single swaps them for in-memory ones)
        services.TryAddSingleton<IConnectionMultiplexer>(provider =>
            RedisStore.Connect(provider.GetRequiredService<IOptions<CacheOptions>>().Value));
        RegisterKeyedRedisStore(services, CacheStoreType.SHARED);
        RegisterKeyedRedisStore(services, CacheStoreType.SERVER);
        services.TryAddSingleton<ICacheManager, CacheManager>();

        return services;
    }

    private static void RegisterKeyedRedisStore(IServiceCollection services, CacheStoreType storeType)
    {
        services.AddKeyedSingleton<IRedisStore>(storeType, (provider, _) =>
        {
            var logger = provider.GetRequiredService<ILogger<RedisStore>>();
            return new RedisStore(storeType, logger, provider.GetRequiredService<IConnectionMultiplexer>());
        });
    }
}
