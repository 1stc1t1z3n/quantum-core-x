using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using QuantumCore.API;
using QuantumCore.Cache;
using QuantumCore.Game.Persistence;

namespace QuantumCore.Game.Services;

/// <summary>
/// Publishes the set of staff account ids in the shared cache for the login server (which may run apart from this process): at start and
/// every <c>Management:StaffList:RefreshSeconds</c> (30), with an expiry of three times that. A permission given in the database reaches the
/// login server within one refresh, so a new staff account can be reached through the site for that long at most; if this server stops, the
/// list expires and the login server refuses (<c>unavailable</c>). Only runs when the management API is on.
/// </summary>
public sealed class StaffAccountsPublisher(IServiceScopeFactory scopes, ICacheManager cache, IConfiguration configuration, TimeProvider? time = null) : BackgroundService
{
    private readonly int _refreshSeconds = int.TryParse(configuration["Management:StaffList:RefreshSeconds"], out var s) && s > 0 ? s : 30;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (configuration["Management:Address"] is not { Length: > 0 }) return;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(_refreshSeconds), time ?? TimeProvider.System);
        do
        {
            try
            {
                await PublishAsync(stoppingToken);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // any failure (the database, the cache, anything else): the next round tries again; meanwhile the list ages and, if it expires, the login server refuses
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    internal async Task PublishAsync(CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        var ids = await scope.ServiceProvider.GetRequiredService<GameDbContext>().PermissionUsers.AsNoTracking()
            .Select(x => x.Player.AccountId).Distinct().ToListAsync(token);
        await cache.Shared.SetAsync(IStaffAccounts.CacheKey, ids, TimeSpan.FromSeconds(_refreshSeconds * 3));
    }
}
