using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using QuantumCore.API;
using QuantumCore.Auth;
using QuantumCore.Auth.Extensions;
using QuantumCore.Auth.Persistence;
using QuantumCore.Extensions;

var hostBuilder = WebApplication.CreateBuilder(args);

hostBuilder.AddServiceDefaults();
hostBuilder.Services.Configure<ConsoleLifetimeOptions>(opts => opts.SuppressStatusMessages = true);
hostBuilder.Services.AddCoreServices(hostBuilder.Configuration);
hostBuilder.Services.AddAuthServices();
hostBuilder.Services.AddHostedService<AuthServer>();
hostBuilder.Services.AddSingleton<IServerBase>(provider =>
    provider.GetServices<IHostedService>().OfType<AuthServer>().Single());

var host = hostBuilder.Build();

host.MapAccountService();

await using (var scope = host.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
    var logger = host.Services.GetRequiredService<ILogger<Program>>();
    logger.LogInformation("Migrating database if necessary...");
    await db.Database.MigrateAsync();
    await db.LockSeedAccountOutsideDevelopmentAsync(host.Environment);
}

host.MapDefaultEndpoints();

await host.RunAsync();