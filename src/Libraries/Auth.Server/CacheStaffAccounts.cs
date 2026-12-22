using QuantumCore.API;
using QuantumCore.Cache;

namespace QuantumCore.Auth;

/// <summary>
/// The staff account ids as the game server published them in the shared cache (<see cref="IStaffAccounts.CacheKey"/>): what the login server
/// uses when it runs apart from the game server. A missing or expired list is "not known" (null), never "nobody is staff".
/// </summary>
public sealed class CacheStaffAccounts(ICacheManager cache) : IStaffAccounts
{
    public async Task<bool?> IsStaffAsync(Guid accountId, CancellationToken token = default)
    {
        var ids = await cache.Shared.GetAsync<List<Guid>>(IStaffAccounts.CacheKey);
        return ids is null ? null : ids.Contains(accountId);
    }
}
