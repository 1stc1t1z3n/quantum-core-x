using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using QuantumCore;
using QuantumCore.API;
using QuantumCore.Game;
using QuantumCore.Game.Extensions;
using QuantumCore.Game.Persistence;
using QuantumCore.Game.Persistence.Entities;

var hostBuilder = QuantumCoreHost.CreateBuilder(args);
hostBuilder.AddServiceDefaults();
hostBuilder.Configuration.AddQuantumCoreDefaults();
hostBuilder.Services.AddGameServices();
hostBuilder.Services.AddHostedService<GameServer>();
hostBuilder.Services.AddSingleton<IGameServer>(provider =>
    provider.GetServices<IHostedService>().OfType<GameServer>().Single());
hostBuilder.Services.AddSingleton<IServerBase>(provider =>
    provider.GetServices<IHostedService>().OfType<GameServer>().Single());

Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); // register korean locale
hostBuilder.Services.Configure<ServiceProviderOptions>(opts =>
{
    opts.ValidateOnBuild = true;
    opts.ValidateScopes = true;
});
var host = hostBuilder.Build();
await using (var scope = host.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<GameDbContext>();
    var logger = host.Services.GetRequiredService<ILogger<Program>>();
    logger.LogInformation("Migrating database if necessary...");
    await db.Database.MigrateAsync();

    // The migrations seed the account admin/admin with the character "Admin" (PID 1) in the Operator group.
    // That is a GM with a known password, so it only stays in Development (Aspire, launchSettings).
    if (!hostBuilder.Environment.IsDevelopment() && await db.RevokeSeedOperatorAsync() > 0)
    {
        logger.LogWarning(
            "Removed the seeded character Admin (PID {PlayerId}) from the Operator group: not in Development",
            PermUser.SeedOperatorPlayerId);
    }
}

await host.RunAsync();