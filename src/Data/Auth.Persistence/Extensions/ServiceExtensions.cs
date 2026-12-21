using Core.Persistence;
using Core.Persistence.Extensions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using QuantumCore.API;

namespace QuantumCore.Auth.Persistence.Extensions;

public static class ServiceExtensions
{
    public static IServiceCollection AddAuthDatabase(this IServiceCollection services)
    {
        services.AddQuantumCoreDatabase(HostingOptions.MODE_AUTH);
        services.AddDbContext<MySqlAuthDbContext>();
        services.AddDbContext<PostgresqlAuthDbContext>();
        services.AddDbContext<SqliteAuthDbContext>();
        services.AddScoped<AuthDbContext>(provider =>
        {
            var options = provider.GetRequiredService<IOptionsSnapshot<DatabaseOptions>>()
                .Get(HostingOptions.MODE_AUTH);
            return options.Provider switch
            {
                DatabaseProvider.MYSQL => provider.GetRequiredService<MySqlAuthDbContext>(),
                DatabaseProvider.POSTGRESQL => provider.GetRequiredService<PostgresqlAuthDbContext>(),
                DatabaseProvider.SQLITE => provider.GetRequiredService<SqliteAuthDbContext>(),
                _ => throw new InvalidOperationException(
                    $"Cannot create db context for out of range provider: {options.Provider}")
            };
        });
        services.AddSingleton<IPasswordHasher, PasswordHasher>();
        services.AddScoped<IAccountRepository, AccountRepository>();
        services.AddScoped<IAccountManager, AccountManager>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<ISanctionService, SanctionService>();
        if (!services.Any(x => x.ServiceType == typeof(GmCommandLog)))
        {
            services.AddSingleton<GmCommandLog>();
            services.AddSingleton<IGmCommandLog>(provider => provider.GetRequiredService<GmCommandLog>());
            services.AddHostedService(provider => provider.GetRequiredService<GmCommandLog>());
        }

        return services;
    }
}
