using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using QuantumCore.Game.Persistence;
using Serilog;
using Serilog.Events;

namespace Game.Tests.Extensions;

public static class ServiceExtensions
{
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

    /// <summary>
    /// Drains the write-behind, then disposes the services. Disposing alone stops the write-behind without
    /// waiting for its consumer (as if the process died), so a batch still being written keeps the SQLite file
    /// open and the next test of a fixture with a fixed file name cannot delete it.
    /// </summary>
    public static async ValueTask DisposeDrainedAsync(this ServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.GetService<WriteBehindQueue>() is { } writeBehind)
        {
            await writeBehind.StopAsync(CancellationToken.None);
        }

        await services.DisposeAsync();
    }
}