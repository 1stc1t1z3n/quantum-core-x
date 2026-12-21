using Core.Persistence;
using Core.Persistence.Extensions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using QuantumCore.API;

namespace QuantumCore.Game.Persistence.Extensions;

public static class ServiceExtensions
{
    public static IServiceCollection AddGameDatabase(this IServiceCollection services)
    {
        services.AddQuantumCoreDatabase(HostingOptions.MODE_GAME);
        services.AddDbContext<MySqlGameDbContext>();
        services.AddDbContext<PostgresqlGameDbContext>();
        services.AddDbContext<SqliteGameDbContext>();
        services.AddScoped<GameDbContext>(provider =>
        {
            var options = provider.GetRequiredService<IOptionsSnapshot<DatabaseOptions>>()
                .Get(HostingOptions.MODE_GAME);
            return options.Provider switch
            {
                DatabaseProvider.MYSQL => provider.GetRequiredService<MySqlGameDbContext>(),
                DatabaseProvider.POSTGRESQL => provider.GetRequiredService<PostgresqlGameDbContext>(),
                DatabaseProvider.SQLITE => provider.GetRequiredService<SqliteGameDbContext>(),
                _ => throw new InvalidOperationException(
                    $"Cannot create db context for out of range provider: {options.Provider}")
            };
        });
        services.AddScoped<IDbPlayerRepository, DbPlayerRepository>();
        services.AddOptions<GmCommandLogOptions>().BindConfiguration(GmCommandLogOptions.CONFIG_SECTION)
            .ValidateDataAnnotations();
        services.TryAddSingleton(TimeProvider.System);
        if (!services.Any(x => x.ServiceType == typeof(GmCommandLog)))
        {
            services.AddSingleton<GmCommandLog>();
            services.AddSingleton<IGmCommandLog>(provider => provider.GetRequiredService<GmCommandLog>());
            services.AddHostedService(provider => provider.GetRequiredService<GmCommandLog>());
        }

        services.AddScoped<IDbPlayerSkillsRepository, DbPlayerSkillsRepository>();
        services.AddScoped<ICommandPermissionRepository, CommandPermissionRepository>();
        services.AddScoped<IItemRepository, ItemRepository>();
        services.AddScoped<IQuestStateRepository, QuestStateRepository>();
        services.AddScoped<IMovementRepository, MovementRepository>();
        services.AddOptions<MovementOptions>().BindConfiguration("Movements");
        services.AddHostedService<MovementRetentionService>();
        services.AddScoped<PlayerSession>(); // the character of the scope that a player entity creates
        // Hosted so the host drains it on shutdown; registered before the servers, so it stops after them
        services.AddSingleton<WriteBehindQueue>();
        services.AddHostedService(provider => provider.GetRequiredService<WriteBehindQueue>());

        return services;
    }
}
