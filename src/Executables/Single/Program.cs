using CommandLine;
using QuantumCore.Single;

await Parser.Default.ParseArguments<SingleRunArgs>(args)
    .WithParsedAsync(async options =>
    {
        var host = SingleHost.CreateBuilder(args).Build();
        await SingleHost.MigrateAsync(host.Services);
        await host.RunAsync();
    });

internal sealed class SingleRunArgs;
